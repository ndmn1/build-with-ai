using System.Net;
using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.CheckIns;

/// <summary>
/// User story 3 (spec scenarios 2, 3 and 6), FR-513 to FR-514, API-09, research R88: the check-in list is newest first, pages by
/// cursor without skipping or repeating, filters, and refuses anything it does not know.
/// </summary>
public sealed class ListCheckInsTests(ApiFactory factory) : CheckInTestBase(factory)
{
    private static readonly DateTimeOffset Base = new(2026, 12, 5, 18, 0, 0, TimeSpan.Zero);

    private async Task<JsonNode> GetAsync(Guid eventId, string query = "", HttpClient? client = null)
    {
        var response = await (client ?? DoorStaff()).GetAsync($"{CheckInsRoute(eventId)}{query}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await ReadJsonAsync(response);
    }

    private async Task<(Guid EventId, Guid TypeId)> ArrangeAsync()
    {
        var eventId = await InsertLiveEventAsync();
        return (eventId, await InsertTicketTypeAsync(eventId, quantity: 500));
    }

    [Fact]
    public async Task An_event_without_check_ins_gives_an_empty_list_and_meta_without_a_cursor()
    {
        var (eventId, _) = await ArrangeAsync();

        var json = await GetAsync(eventId);

        json["data"]!.AsArray().ShouldBeEmpty();
        var meta = json["meta"]!.AsObject();
        meta["pageSize"]!.GetValue<int>().ShouldBe(20);
        meta["hasMore"]!.GetValue<bool>().ShouldBeFalse();
        meta.ContainsKey("nextCursor").ShouldBeFalse();
    }

    [Fact]
    public async Task Rows_have_the_documented_fields_the_code_prefix_only_and_no_buyer()
    {
        var (eventId, typeId) = await ArrangeAsync();
        var ticket = await IssueTicketAsync(eventId, typeId);
        await InsertCheckInAsync(eventId, ticket, Base, "North door", "dana", "Dana Door", ticketTypeId: typeId);

        var json = await GetAsync(eventId);

        var row = json["data"]!.AsArray().Single()!;
        row.AsObject().Select(p => p.Key).ShouldBe(["id", "ticketId", "codePrefix", "ticketTypeName", "checkedInAt", "gate", "staffId", "staffName"], ignoreOrder: true);
        row["codePrefix"]!.GetValue<string>().ShouldBe(ticket.Code[..4]);
        row["gate"]!.GetValue<string>().ShouldBe("North door");
        row["staffId"]!.GetValue<string>().ShouldBe("dana");
        var text = json.ToJsonString();
        text.ShouldNotContain(ticket.Code);
        text.ShouldNotContain("Ada Attendee");
        text.ShouldNotContain("ada@example.com");
    }

    [Fact]
    public async Task Newest_first_with_ties_broken_by_id_descending()
    {
        var (eventId, typeId) = await ArrangeAsync();
        var tickets = await IssueTicketsAsync(eventId, typeId, 4);
        var low = Guid.Parse("00000000-0000-7000-8000-000000000001");
        var high = Guid.Parse("00000000-0000-7000-8000-000000000002");
        await InsertCheckInAsync(eventId, tickets[0], Base, id: low);
        await InsertCheckInAsync(eventId, tickets[1], Base, id: high);
        var older = await InsertCheckInAsync(eventId, tickets[2], Base.AddMinutes(-5));
        var newest = await InsertCheckInAsync(eventId, tickets[3], Base.AddMinutes(5));

        var ids = (await GetAsync(eventId))["data"]!.AsArray().Select(r => r!["id"]!.GetValue<Guid>()).ToList();

        ids.ShouldBe([newest, high, low, older]);
    }

    [Fact]
    public async Task The_page_size_defaults_to_20_and_pages_follow_the_cursor_to_the_end_without_repeats()
    {
        var (eventId, typeId) = await ArrangeAsync();
        var tickets = await IssueTicketsAsync(eventId, typeId, 45);
        for (var i = 0; i < tickets.Count; i++)
        {
            await InsertCheckInAsync(eventId, tickets[i], Base.AddSeconds(i));
        }

        var seen = new List<Guid>();
        var first = await GetAsync(eventId);
        first["data"]!.AsArray().Count.ShouldBe(20);
        first["meta"]!["pageSize"]!.GetValue<int>().ShouldBe(20);
        first["meta"]!["hasMore"]!.GetValue<bool>().ShouldBeTrue();
        var pages = 1;
        var page = first;
        while (true)
        {
            seen.AddRange(page["data"]!.AsArray().Select(r => r!["id"]!.GetValue<Guid>()));
            if (!page["meta"]!["hasMore"]!.GetValue<bool>())
            {
                page["meta"]!.AsObject().ContainsKey("nextCursor").ShouldBeFalse();
                break;
            }

            var cursor = Uri.EscapeDataString(page["meta"]!["nextCursor"]!.GetValue<string>());
            page = await GetAsync(eventId, $"?cursor={cursor}");
            pages++;
        }

        pages.ShouldBe(3);
        seen.Count.ShouldBe(45);
        seen.Distinct().Count().ShouldBe(45);
    }

    [Fact]
    public async Task The_page_size_is_at_most_100_and_at_least_1()
    {
        var (eventId, _) = await ArrangeAsync();

        (await GetAsync(eventId, "?pageSize=100"))["meta"]!["pageSize"]!.GetValue<int>().ShouldBe(100);
        foreach (var bad in new[] { 0, 101, -1 })
        {
            var response = await DoorStaff().GetAsync($"{CheckInsRoute(eventId)}?pageSize={bad}");
            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }
    }

    [Fact]
    public async Task Check_ins_added_between_two_pages_are_neither_skipped_nor_repeated()
    {
        var (eventId, typeId) = await ArrangeAsync();
        var tickets = await IssueTicketsAsync(eventId, typeId, 8);
        for (var i = 0; i < 6; i++)
        {
            await InsertCheckInAsync(eventId, tickets[i], Base.AddSeconds(i));
        }

        var first = await GetAsync(eventId, "?pageSize=3");
        var firstIds = first["data"]!.AsArray().Select(r => r!["id"]!.GetValue<Guid>()).ToList();
        var late = await InsertCheckInAsync(eventId, tickets[6], Base.AddMinutes(10));
        var early = await InsertCheckInAsync(eventId, tickets[7], Base.AddMinutes(-10));
        var cursor = Uri.EscapeDataString(first["meta"]!["nextCursor"]!.GetValue<string>());

        var second = await GetAsync(eventId, $"?pageSize=100&cursor={cursor}");
        var secondIds = second["data"]!.AsArray().Select(r => r!["id"]!.GetValue<Guid>()).ToList();

        secondIds.Count.ShouldBe(4);
        secondIds.ShouldNotContain(late);
        secondIds.ShouldContain(early);
        secondIds.Intersect(firstIds).ShouldBeEmpty();
    }

    [Fact]
    public async Task Filters_by_gate_ignoring_case_by_staff_id_and_by_an_inclusive_time_range()
    {
        var (eventId, typeId) = await ArrangeAsync();
        var tickets = await IssueTicketsAsync(eventId, typeId, 4);
        var a = await InsertCheckInAsync(eventId, tickets[0], Base, "North door", "dana");
        var b = await InsertCheckInAsync(eventId, tickets[1], Base.AddMinutes(1), "South door", "sam");
        var c = await InsertCheckInAsync(eventId, tickets[2], Base.AddMinutes(2), "north door", "sam");
        await InsertCheckInAsync(eventId, tickets[3], Base.AddMinutes(3), null, "dana");

        static List<Guid> Ids(JsonNode json) => json["data"]!.AsArray().Select(r => r!["id"]!.GetValue<Guid>()).ToList();

        Ids(await GetAsync(eventId, "?gate=NORTH%20DOOR")).ShouldBe([c, a]);
        Ids(await GetAsync(eventId, "?staffId=sam")).ShouldBe([c, b]);
        Ids(await GetAsync(eventId, "?staffId=SAM")).ShouldBeEmpty();
        var from = Uri.EscapeDataString(Base.AddMinutes(1).ToString("O"));
        var to = Uri.EscapeDataString(Base.AddMinutes(2).ToString("O"));
        Ids(await GetAsync(eventId, $"?from={from}&to={to}")).ShouldBe([c, b]);
        Ids(await GetAsync(eventId, $"?from={from}&to={to}&gate=south%20door")).ShouldBe([b]);
    }

    [Fact]
    public async Task From_after_to_a_malformed_cursor_an_unknown_parameter_and_a_sort_are_400()
    {
        var (eventId, _) = await ArrangeAsync();
        var later = Uri.EscapeDataString(Base.AddHours(1).ToString("O"));
        var earlier = Uri.EscapeDataString(Base.ToString("O"));

        var reversed = await DoorStaff().GetAsync($"{CheckInsRoute(eventId)}?from={later}&to={earlier}");
        var cursor = await DoorStaff().GetAsync($"{CheckInsRoute(eventId)}?cursor=not-a-cursor");
        var unknown = await DoorStaff().GetAsync($"{CheckInsRoute(eventId)}?color=red");
        var sort = await DoorStaff().GetAsync($"{CheckInsRoute(eventId)}?sort=gate");

        reversed.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        cursor.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ReadJsonAsync(cursor))["errors"]!.AsObject().ContainsKey("cursor").ShouldBeTrue();
        unknown.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        sort.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task The_ticket_type_name_is_the_name_at_check_in_time_and_a_deleted_event_is_not_found()
    {
        var (eventId, typeId) = await ArrangeAsync();
        var ticket = await IssueTicketAsync(eventId, typeId);
        await InsertCheckInAsync(eventId, ticket, Base, ticketTypeId: typeId, ticketTypeName: "Early bird");

        (await GetAsync(eventId))["data"]![0]!["ticketTypeName"]!.GetValue<string>().ShouldBe("Early bird");

        await OrderTestHelpers.ExecuteAsync(Factory.ConnectionString, "UPDATE events SET is_deleted = true, deleted_at = now(), deleted_by = 'seed' WHERE id = @id", eventId);
        (await DoorStaff().GetAsync(CheckInsRoute(eventId))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
