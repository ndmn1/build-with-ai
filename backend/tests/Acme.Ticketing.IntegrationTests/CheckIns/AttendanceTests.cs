using System.Net;
using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.CheckIns;

/// <summary>User story 3 (spec scenarios 1 and 6), FR-512, SC-508: issued, checked in and not yet, in total and per ticket type.</summary>
public sealed class AttendanceTests(ApiFactory factory) : CheckInTestBase(factory)
{
    private static readonly DateTimeOffset At = new(2026, 12, 5, 18, 0, 0, TimeSpan.Zero);

    private async Task<JsonNode> SummaryAsync(Guid eventId, HttpClient? client = null)
    {
        var response = await (client ?? EventManager()).GetAsync(AttendanceRoute(eventId));
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await ReadJsonAsync(response);
    }

    private static void ShouldAgree(JsonNode node, int issued, int checkedIn, int notYet)
    {
        node["issued"]!.GetValue<int>().ShouldBe(issued);
        node["checkedIn"]!.GetValue<int>().ShouldBe(checkedIn);
        node["notYet"]!.GetValue<int>().ShouldBe(notYet);
        (checkedIn + notYet).ShouldBe(issued);
    }

    [Fact]
    public async Task One_hundred_and_twenty_tickets_with_45_checked_in_give_120_45_75_in_total_and_per_type()
    {
        var eventId = await InsertLiveEventAsync();
        var general = await InsertTicketTypeAsync(eventId, name: "General admission");
        var vip = await InsertTicketTypeAsync(eventId, name: "VIP", quantity: 50);
        var generalTickets = await IssueTicketsAsync(eventId, general, 100);
        var vipTickets = await IssueTicketsAsync(eventId, vip, 20, typeName: "VIP");
        for (var i = 0; i < 40; i++)
        {
            await InsertCheckInAsync(eventId, generalTickets[i], At.AddSeconds(i), ticketTypeId: general);
        }

        for (var i = 0; i < 5; i++)
        {
            await InsertCheckInAsync(eventId, vipTickets[i], At.AddSeconds(100 + i), ticketTypeId: vip, ticketTypeName: "VIP");
        }

        var json = await SummaryAsync(eventId);

        var data = json["data"]!;
        data["eventId"]!.GetValue<Guid>().ShouldBe(eventId);
        ShouldAgree(data, 120, 45, 75);
        json["meta"]!.AsObject().ShouldBeEmpty();
        var types = data["ticketTypes"]!.AsArray();
        types.Count.ShouldBe(2);
        var g = types.Single(t => t!["ticketTypeName"]!.GetValue<string>() == "General admission")!;
        var v = types.Single(t => t!["ticketTypeName"]!.GetValue<string>() == "VIP")!;
        ShouldAgree(g, 100, 40, 60);
        ShouldAgree(v, 20, 5, 15);
        g["ticketTypeId"]!.GetValue<Guid>().ShouldBe(general);
    }

    [Fact]
    public async Task An_event_with_no_check_ins_shows_zero_and_ticket_types_without_tickets_show_zeros()
    {
        var eventId = await InsertLiveEventAsync();
        var used = await InsertTicketTypeAsync(eventId, name: "General admission");
        await InsertTicketTypeAsync(eventId, name: "Backstage", quantity: 5);
        await IssueTicketsAsync(eventId, used, 3);

        var data = (await SummaryAsync(eventId))["data"]!;

        ShouldAgree(data, 3, 0, 3);
        var types = data["ticketTypes"]!.AsArray();
        types.Count.ShouldBe(2);
        ShouldAgree(types.Single(t => t!["ticketTypeName"]!.GetValue<string>() == "Backstage")!, 0, 0, 0);
    }

    [Fact]
    public async Task A_void_ticket_never_checked_in_is_not_issued_and_a_refund_after_check_in_keeps_it_issued_and_checked_in()
    {
        var eventId = await InsertLiveEventAsync();
        var typeId = await InsertTicketTypeAsync(eventId);
        await IssueTicketsAsync(eventId, typeId, 2, orderStatus: "refunded");
        var (orderId, tickets) = await BuyAsync(eventId, typeId, 2);
        await AdmitAsync(DoorStaff(), eventId, tickets[0].Code);
        await RefundAsync(orderId);

        var data = (await SummaryAsync(eventId))["data"]!;

        ShouldAgree(data, 1, 1, 0);
    }

    [Fact]
    public async Task A_deleted_ticket_type_keeps_its_name_with_a_null_id()
    {
        var eventId = await InsertLiveEventAsync();
        var typeId = await InsertTicketTypeAsync(eventId, name: "Early bird");
        var ticket = await IssueTicketAsync(eventId, typeId, typeName: "Early bird");
        await InsertCheckInAsync(eventId, ticket, At, ticketTypeId: typeId, ticketTypeName: "Early bird");
        await OrderTestHelpers.ExecuteAsync(Factory.ConnectionString, "DELETE FROM ticket_types WHERE id = @id", typeId);

        var data = (await SummaryAsync(eventId))["data"]!;

        ShouldAgree(data, 1, 1, 0);
        data["ticketTypes"]!.AsArray().Single()!["ticketTypeName"]!.GetValue<string>().ShouldBe("Early bird");
    }

    [Fact]
    public async Task Any_query_parameter_is_400_and_an_unknown_event_is_404()
    {
        var (eventId, _, _) = await ArrangeTicketAsync();

        var withQuery = await EventManager().GetAsync($"{AttendanceRoute(eventId)}?pageSize=5");
        var unknown = await EventManager().GetAsync(AttendanceRoute(Guid.NewGuid()));

        withQuery.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        unknown.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Checking_in_moves_one_ticket_from_not_yet_to_checked_in()
    {
        var eventId = await InsertLiveEventAsync();
        var typeId = await InsertTicketTypeAsync(eventId);
        var tickets = await IssueTicketsAsync(eventId, typeId, 3);

        ShouldAgree((await SummaryAsync(eventId))["data"]!, 3, 0, 3);
        await AdmitAsync(DoorStaff(), eventId, tickets[0].Code);
        ShouldAgree((await SummaryAsync(eventId, DoorStaff()))["data"]!, 3, 1, 2);
    }
}
