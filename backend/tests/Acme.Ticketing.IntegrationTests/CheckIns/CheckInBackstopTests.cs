using System.Net;
using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.CheckIns;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Identity;
using Acme.Ticketing.Domain.CheckIns;
using Acme.Ticketing.Infrastructure.Persistence;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Acme.Ticketing.IntegrationTests.CheckIns;

/// <summary>
/// FR-506, FR-520, research R83 and R92, DAT-05: the database is the last line of defence. A second check-in of one ticket
/// cannot exist, a check-in cannot be changed or deleted, and a refund racing a check-in is resolved without a deadlock.
/// </summary>
public sealed class CheckInBackstopTests(ApiFactory factory) : CheckInTestBase(factory)
{
    private static readonly DateTimeOffset At = new(2026, 12, 5, 18, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task A_raw_insert_of_a_second_check_in_for_one_ticket_fails_on_the_unique_index()
    {
        var (eventId, typeId, ticket) = await ArrangeTicketAsync();
        await InsertCheckInAsync(eventId, ticket, At, ticketTypeId: typeId);

        var failure = await Should.ThrowAsync<PostgresException>(() => InsertCheckInAsync(eventId, ticket, At.AddMinutes(1), ticketTypeId: typeId));

        failure.SqlState.ShouldBe(PostgresErrorCodes.UniqueViolation);
        failure.ConstraintName.ShouldBe("ux_check_ins_ticket_id");
        (await CheckInRowsAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task A_unique_violation_that_reaches_the_unit_of_work_is_a_conflict_with_the_check_in_detail_not_a_server_error()
    {
        var (eventId, typeId, ticket) = await ArrangeTicketAsync();
        await InsertCheckInAsync(eventId, ticket, At, ticketTypeId: typeId);
        await using var scope = Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Use(TestData.OrganizerA);
        var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        db.Add(CheckIn.Record(eventId, ticket.Id, typeId, "General admission", At.AddMinutes(1), null, "door-9", "Nina"));

        var conflict = await Should.ThrowAsync<ConflictException>(() => unitOfWork.SaveChangesAsync(CancellationToken.None));

        conflict.Message.ShouldBe(CheckInService.AlreadyCheckedInDetail);
        conflict.IsConcurrentChange.ShouldBeFalse();
        (await CheckInRowsAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task A_raw_update_or_delete_of_a_check_in_is_refused_by_the_trigger()
    {
        var (eventId, typeId, ticket) = await ArrangeTicketAsync();
        var id = await InsertCheckInAsync(eventId, ticket, At, "North door", ticketTypeId: typeId);

        var update = await Should.ThrowAsync<PostgresException>(() =>
            OrderTestHelpers.ExecuteAsync(Factory.ConnectionString, "UPDATE check_ins SET gate = 'Other door' WHERE id = @id", id));
        var staff = await Should.ThrowAsync<PostgresException>(() =>
            OrderTestHelpers.ExecuteAsync(Factory.ConnectionString, "UPDATE check_ins SET staff_id = 'someone-else' WHERE id = @id", id));
        var delete = await Should.ThrowAsync<PostgresException>(() =>
            OrderTestHelpers.ExecuteAsync(Factory.ConnectionString, "DELETE FROM check_ins WHERE id = @id", id));

        foreach (var failure in new[] { update, staff, delete })
        {
            failure.MessageText.ShouldBe("check-ins are append-only");
        }

        (await OrderTestHelpers.ScalarAsync<string>(Factory.ConnectionString, "SELECT gate FROM check_ins WHERE id = @id", id)).ShouldBe("North door");
    }

    [Fact]
    public async Task Removing_a_ticket_type_only_clears_the_reference_and_keeps_the_check_in_and_its_type_name()
    {
        var (eventId, typeId, ticket) = await ArrangeTicketAsync();
        var id = await InsertCheckInAsync(eventId, ticket, At, ticketTypeId: typeId, ticketTypeName: "General admission");

        await OrderTestHelpers.ExecuteAsync(Factory.ConnectionString, "DELETE FROM ticket_types WHERE id = @id", typeId);

        (await OrderTestHelpers.ScalarAsync<string>(Factory.ConnectionString, "SELECT ticket_type_name FROM check_ins WHERE id = @id", id)).ShouldBe("General admission");
        (await OrderTestHelpers.ScalarAsync<long>(Factory.ConnectionString, "SELECT count(*) FROM check_ins WHERE id = @id AND ticket_type_id IS NULL", id)).ShouldBe(1);
    }

    [Fact]
    public async Task A_refund_after_a_check_in_leaves_the_check_in_and_the_ticket_state_is_still_derived_from_it()
    {
        var eventId = await InsertLiveEventAsync();
        var typeId = await InsertTicketTypeAsync(eventId);
        var (orderId, tickets) = await BuyAsync(eventId, typeId, 1);
        await AdmitAsync(DoorStaff(), eventId, tickets[0].Code);

        await RefundAsync(orderId);

        (await CheckInRowsAsync()).ShouldBe(1);
        (await OrderTestHelpers.ScalarAsync<string>(Factory.ConnectionString, "SELECT status FROM tickets WHERE id = @id", tickets[0].Id)).ShouldBe("void");
        var again = await CheckInAsync(DoorStaff("door-2"), eventId, tickets[0].Code);
        again.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await ReadJsonAsync(again))["type"]!.GetValue<string>().ShouldEndWith("/ticket-already-checked-in");
    }

    [Fact]
    public async Task A_check_in_after_a_refund_sees_void()
    {
        var eventId = await InsertLiveEventAsync();
        var typeId = await InsertTicketTypeAsync(eventId);
        var (orderId, tickets) = await BuyAsync(eventId, typeId, 1);
        await RefundAsync(orderId);

        var response = await CheckInAsync(DoorStaff(), eventId, tickets[0].Code);

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await ReadJsonAsync(response))["type"]!.GetValue<string>().ShouldEndWith("/ticket-void");
        (await CheckInRowsAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task A_refund_and_a_check_in_racing_fifty_times_never_deadlock_and_each_ends_in_a_consistent_state()
    {
        var eventId = await InsertLiveEventAsync();
        var typeId = await InsertTicketTypeAsync(eventId, quantity: 100);
        var orders = new List<(Guid OrderId, IssuedTicket Ticket)>();
        for (var i = 0; i < 50; i++)
        {
            var (orderId, tickets) = await BuyAsync(eventId, typeId, 1);
            orders.Add((orderId, tickets[0]));
        }

        var door = DoorStaff();
        var outcomes = await Task.WhenAll(orders.Select(async o =>
        {
            var refund = RefundResponseAsync(o.OrderId);
            var checkIn = CheckInAsync(door, eventId, o.Ticket.Code);
            await Task.WhenAll(refund, checkIn);
            return (o.Ticket, Refund: await refund, CheckIn: await checkIn);
        }));

        foreach (var outcome in outcomes)
        {
            outcome.Refund.ShouldBe(HttpStatusCode.OK);
            outcome.CheckIn.StatusCode.ShouldBeOneOf(HttpStatusCode.Created, HttpStatusCode.UnprocessableEntity);
            var recorded = await OrderTestHelpers.ScalarAsync<long>(Factory.ConnectionString, $"SELECT count(*) FROM check_ins WHERE ticket_id = '{outcome.Ticket.Id}'");
            recorded.ShouldBe(outcome.CheckIn.StatusCode == HttpStatusCode.Created ? 1 : 0);
            if (outcome.CheckIn.StatusCode == HttpStatusCode.UnprocessableEntity)
            {
                (await ReadJsonAsync(outcome.CheckIn))["type"]!.GetValue<string>().ShouldEndWith("/ticket-void");
            }
        }
    }

    private async Task<HttpStatusCode> RefundResponseAsync(Guid orderId) => (await PostAsync(Client, RefundRoute(orderId), null)).StatusCode;
}
