using System.Net;
using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.CheckIns;

/// <summary>User story 3 (spec scenario 4), FR-512, FR-523: a read-only look at one ticket, without secrets.</summary>
public sealed class TicketLookupTests(ApiFactory factory) : CheckInTestBase(factory)
{
    private const string ProblemBase = "https://api.acme-ticketing.example/problems/";

    private async Task<JsonNode> LookedUpAsync(Guid eventId, string code, HttpClient? client = null)
    {
        var response = await LookupAsync(client ?? DoorStaff(), eventId, code);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await ReadJsonAsync(response);
    }

    [Fact]
    public async Task A_valid_ticket_reports_valid_without_a_check_in_and_without_the_buyer_order_or_full_code()
    {
        var (eventId, _, ticket) = await ArrangeTicketAsync();

        var json = await LookedUpAsync(eventId, ticket.Code);

        var data = json["data"]!;
        data["status"]!.GetValue<string>().ShouldBe("valid");
        data["eventId"]!.GetValue<Guid>().ShouldBe(eventId);
        data["eventTitle"]!.GetValue<string>().ShouldBe("Spring Festival");
        data["ticketTypeName"]!.GetValue<string>().ShouldBe("General admission");
        data.AsObject().ContainsKey("checkIn").ShouldBeFalse();
        var text = json.ToJsonString();
        text.ShouldNotContain(ticket.Code);
        text.ShouldNotContain(ticket.OrderId.ToString());
        text.ShouldNotContain("Ada Attendee");
        text.ShouldNotContain("ada@example.com");
    }

    [Fact]
    public async Task A_void_ticket_reports_void_and_a_checked_in_one_reports_the_check_in_details()
    {
        var eventId = await InsertLiveEventAsync();
        var typeId = await InsertTicketTypeAsync(eventId);
        var voided = await IssueTicketAsync(eventId, typeId, orderStatus: "refunded");
        var used = await IssueTicketAsync(eventId, typeId);
        await AdmitAsync(DoorStaff("dana", "Dana Door"), eventId, used.Code, "North door");

        var voidData = (await LookedUpAsync(eventId, voided.Code))["data"]!;
        var usedData = (await LookedUpAsync(eventId, used.Code))["data"]!;

        voidData["status"]!.GetValue<string>().ShouldBe("void");
        voidData.AsObject().ContainsKey("checkIn").ShouldBeFalse();
        usedData["status"]!.GetValue<string>().ShouldBe("checkedIn");
        usedData["checkIn"]!["gate"]!.GetValue<string>().ShouldBe("North door");
        usedData["checkIn"]!["staffName"]!.GetValue<string>().ShouldBe("Dana Door");
        usedData["checkIn"]!["checkedInAt"]!.GetValue<DateTimeOffset>().ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddMinutes(-1));
    }

    [Fact]
    public async Task A_ticket_refunded_after_check_in_still_reports_checked_in()
    {
        var eventId = await InsertLiveEventAsync();
        var typeId = await InsertTicketTypeAsync(eventId);
        var (orderId, tickets) = await BuyAsync(eventId, typeId, 1);
        await AdmitAsync(DoorStaff(), eventId, tickets[0].Code);
        await RefundAsync(orderId);

        (await LookedUpAsync(eventId, tickets[0].Code))["data"]!["status"]!.GetValue<string>().ShouldBe("checkedIn");
    }

    [Fact]
    public async Task A_ticket_of_another_event_returns_its_own_event_id_and_title()
    {
        var (eventId, _, _) = await ArrangeTicketAsync();
        var otherEvent = await InsertLiveEventAsync(title: "Winter Gala");
        var otherType = await InsertTicketTypeAsync(otherEvent);
        var other = await IssueTicketAsync(otherEvent, otherType);

        var data = (await LookedUpAsync(eventId, other.Code))["data"]!;

        data["eventId"]!.GetValue<Guid>().ShouldBe(otherEvent);
        data["eventTitle"]!.GetValue<string>().ShouldBe("Winter Gala");
    }

    [Fact]
    public async Task Lookups_need_no_key_change_nothing_and_work_for_every_staff_role()
    {
        var (eventId, _, ticket) = await ArrangeTicketAsync();
        var versionBefore = await OrderTestHelpers.ScalarAsync<long>(Factory.ConnectionString, "SELECT version FROM tickets WHERE id = @id", ticket.Id);

        foreach (var client in new[] { DoorStaff(), EventManager(), Client })
        {
            await LookedUpAsync(eventId, ticket.Code, client);
            await LookedUpAsync(eventId, ticket.Code, client);
        }

        (await CheckInRowsAsync()).ShouldBe(0);
        (await CheckInAuditRecordsAsync()).ShouldBe(0);
        (await OrderTestHelpers.ScalarAsync<long>(Factory.ConnectionString, "SELECT version FROM tickets WHERE id = @id", ticket.Id)).ShouldBe(versionBefore);
    }

    [Fact]
    public async Task A_blank_code_is_400_and_malformed_unknown_and_foreign_codes_are_the_same_404()
    {
        var (eventId, _, _) = await ArrangeTicketAsync();
        var foreignEvent = await InsertLiveEventAsync(TestData.OrganizerB);
        var foreignType = await InsertTicketTypeAsync(foreignEvent, tenantId: TestData.OrganizerB);
        var foreign = await IssueTicketAsync(foreignEvent, foreignType, TestData.OrganizerB);

        (await LookupAsync(DoorStaff(), eventId, "  ")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await LookupAsync(DoorStaff(), eventId, null)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var texts = new List<string>();
        foreach (var code in new[] { "not-a-code", "01HZX3K9M2Q7V8W4R6T5Y0B1CD", foreign.Code })
        {
            var response = await LookupAsync(DoorStaff(), eventId, code);
            response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            var problem = await ReadJsonAsync(response);
            problem["type"]!.GetValue<string>().ShouldBe($"{ProblemBase}ticket-code-not-recognized");
            texts.Add(StableProblemText(problem));
        }

        texts.Distinct().Count().ShouldBe(1);
    }
}
