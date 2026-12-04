using System.Net;
using Acme.Ticketing.Application.CheckIns;
using Acme.Ticketing.Application.Identity;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Acme.Ticketing.IntegrationTests.CheckIns;

/// <summary>
/// Edge case "shutting down", research R96: a request that is cancelled before its commit leaves neither a check-in nor an
/// audit record and releases its key; a committed check-in whose answer was lost is found again by the same key or by the
/// ticket.
/// </summary>
public sealed class CheckInCancellationTests(ApiFactory factory) : CheckInTestBase(factory)
{
    private async Task<NpgsqlTransaction> HoldTicketAsync(NpgsqlConnection connection, Guid ticketId)
    {
        await connection.OpenAsync();
        var transaction = await connection.BeginTransactionAsync();
        await using var hold = new NpgsqlCommand("SELECT 1 FROM tickets WHERE id = @id FOR UPDATE", connection, transaction);
        hold.Parameters.AddWithValue("id", ticketId);
        await hold.ExecuteScalarAsync();
        return transaction;
    }

    [Fact]
    public async Task A_service_call_cancelled_while_waiting_for_the_ticket_lock_records_nothing_and_a_retry_succeeds()
    {
        var (eventId, _, ticket) = await ArrangeTicketAsync();
        await using var blocker = new NpgsqlConnection(Factory.ConnectionString);
        await using var transaction = await HoldTicketAsync(blocker, ticket.Id);
        await using var scope = Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Use(TestData.OrganizerA);
        scope.ServiceProvider.GetRequiredService<CurrentUser>().Use("door-1", "Dana Door");
        var service = scope.ServiceProvider.GetRequiredService<ICheckInService>();
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

        await Should.ThrowAsync<OperationCanceledException>(() => service.AdmitAsync(eventId, ticket.Code, null, cancel.Token));
        await transaction.RollbackAsync();

        (await CheckInRowsAsync()).ShouldBe(0);
        (await CheckInAuditRecordsAsync()).ShouldBe(0);
        (await CheckInAsync(DoorStaff(), eventId, ticket.Code)).StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task A_request_abandoned_by_the_client_before_commit_leaves_nothing_and_its_key_can_be_used_again()
    {
        var (eventId, _, ticket) = await ArrangeTicketAsync();
        var door = DoorStaff();
        await using var blocker = new NpgsqlConnection(Factory.ConnectionString);
        await using var transaction = await HoldTicketAsync(blocker, ticket.Id);
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

        await Should.ThrowAsync<OperationCanceledException>(async () =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, CheckInsRoute(eventId))
            {
                Content = System.Net.Http.Json.JsonContent.Create(new { ticketCode = ticket.Code }),
            };
            request.Headers.Add("Idempotency-Key", "key-abandoned");
            await door.SendAsync(request, cancel.Token);
        });
        await Task.Delay(500);
        await transaction.RollbackAsync();

        (await CheckInRowsAsync()).ShouldBe(0);
        (await CheckInAuditRecordsAsync()).ShouldBe(0);
        var retry = await CheckInAsync(door, eventId, ticket.Code, key: "key-abandoned");
        retry.StatusCode.ShouldBe(HttpStatusCode.Created, await retry.Content.ReadAsStringAsync());
        retry.Headers.Contains("Idempotency-Replayed").ShouldBeFalse();
        (await CheckInRowsAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task After_a_committed_check_in_whose_answer_was_lost_the_same_key_replays_it_and_a_new_key_finds_the_first_check_in()
    {
        var (eventId, _, ticket) = await ArrangeTicketAsync();
        var door = DoorStaff("dana", "Dana Door");
        var lost = await CheckInAsync(door, eventId, ticket.Code, "North door", "key-lost");
        var firstBody = await ReadJsonAsync(lost);
        lost.Dispose();

        var sameKey = await CheckInAsync(door, eventId, ticket.Code, "North door", "key-lost");
        var newKey = await CheckInAsync(door, eventId, ticket.Code, "North door", "key-fresh");

        sameKey.StatusCode.ShouldBe(HttpStatusCode.Created);
        sameKey.Headers.Contains("Idempotency-Replayed").ShouldBeTrue();
        (await ReadJsonAsync(sameKey))["data"]!["checkedInAt"]!.GetValue<DateTimeOffset>().ShouldBe(firstBody["data"]!["checkedInAt"]!.GetValue<DateTimeOffset>());
        newKey.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var problem = await ReadJsonAsync(newKey);
        problem["gate"]!.GetValue<string>().ShouldBe("North door");
        problem["staffName"]!.GetValue<string>().ShouldBe("Dana Door");
        problem["checkedInAt"]!.GetValue<DateTimeOffset>().ShouldBe(firstBody["data"]!["checkedInAt"]!.GetValue<DateTimeOffset>());
        (await CheckInRowsAsync()).ShouldBe(1);
    }
}
