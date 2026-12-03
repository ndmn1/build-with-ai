using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Audit;

/// <summary>
/// US4-7 to US4-9, SC-110 (FR-127; contracts/audit-records-api.md): organizer administrators list their own
/// organizer's records, newest first, paged and filtered; nobody else can.
/// </summary>
public sealed class ListAuditRecordsTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 1, 8, 0, 0, TimeSpan.Zero);

    private HttpClient AdminA => ClientFor("ada", TestData.OrganizerA, [TestTokens.OrganizerAdmin]);

    [Fact]
    public async Task An_administrator_sees_only_their_organizers_records_newest_first_with_id_tie_break()
    {
        var oldest = await Insert(TestData.OrganizerA, T0);
        var tieLow = await Insert(TestData.OrganizerA, T0.AddHours(1), id: Guid.Parse("0193f1d2-0000-7000-8000-00000000a001"));
        var tieHigh = await Insert(TestData.OrganizerA, T0.AddHours(1), id: Guid.Parse("0193f1d2-0000-7000-8000-00000000a002"));
        var newest = await Insert(TestData.OrganizerA, T0.AddHours(2));
        await Insert(TestData.OrganizerB, T0.AddHours(3));

        var page = await ListAsync(AdminA, string.Empty);

        Ids(page).ShouldBe([newest, tieHigh, tieLow, oldest]);
        page["meta"]!["page"]!.GetValue<int>().ShouldBe(1);
        page["meta"]!["pageSize"]!.GetValue<int>().ShouldBe(20);
        page["meta"]!["totalCount"]!.GetValue<int>().ShouldBe(4);
        page["meta"]!["totalPages"]!.GetValue<int>().ShouldBe(1);
    }

    [Fact]
    public async Task A_record_has_the_contract_shape_and_no_organizer()
    {
        var created = await CreateEventAsync();
        var id = created["id"]!.GetValue<Guid>();

        var record = (await ListAsync(Client, $"?itemId={id}"))["data"]!.AsArray().ShouldHaveSingleItem()!;

        record.AsObject().Select(p => p.Key).ShouldBe(
            ["id", "occurredAt", "actor", "action", "itemType", "itemId", "outcome", "correlationId", "changes"], ignoreOrder: true);
        record["actor"]!["id"]!.GetValue<string>().ShouldBe(DefaultUserId);
        record["actor"]!["name"]!.GetValue<string>().ShouldBe(DefaultDisplayName);
        record["action"]!.GetValue<string>().ShouldBe("event.created");
        record["itemType"]!.GetValue<string>().ShouldBe("event");
        record["itemId"]!.GetValue<Guid>().ShouldBe(id);
        record["outcome"]!.GetValue<string>().ShouldBe("succeeded");
        record["changes"]!.AsArray().ShouldBeEmpty();
        record.ToJsonString().ShouldNotContain("tenant", Case.Insensitive);
        record.ToJsonString().ShouldNotContain(TestData.OrganizerA.ToString());
    }

    [Fact]
    public async Task Pages_hold_at_most_the_page_size_and_a_page_beyond_the_last_is_empty()
    {
        for (var i = 0; i < 25; i++)
        {
            await Insert(TestData.OrganizerA, T0.AddMinutes(i));
        }

        var first = await ListAsync(AdminA, "?pageSize=10");
        var third = await ListAsync(AdminA, "?pageSize=10&page=3");
        var beyond = await ListAsync(AdminA, "?pageSize=10&page=4");
        var largest = await ListAsync(AdminA, "?pageSize=100&page=2147483647");
        var max = await ListAsync(AdminA, "?pageSize=100");

        first["data"]!.AsArray().Count.ShouldBe(10);
        first["meta"]!["totalPages"]!.GetValue<int>().ShouldBe(3);
        third["data"]!.AsArray().Count.ShouldBe(5);
        beyond["data"]!.AsArray().ShouldBeEmpty();
        beyond["meta"]!["totalCount"]!.GetValue<int>().ShouldBe(25);
        largest["data"]!.AsArray().ShouldBeEmpty();
        max["data"]!.AsArray().Count.ShouldBe(25);
    }

    [Fact]
    public async Task Each_filter_returns_only_matching_records()
    {
        var item = Guid.CreateVersion7();
        var history1 = await Insert(TestData.OrganizerA, T0, itemId: item, action: "event.created");
        var history2 = await Insert(TestData.OrganizerA, T0.AddHours(1), itemId: item, action: "event.updated", actorId: "grace");
        var deleted = await Insert(TestData.OrganizerA, T0.AddHours(2), action: "event.deleted", actorId: "grace");
        var other = await Insert(TestData.OrganizerA, T0.AddHours(3), itemType: "venue", action: "venue.created");
        await Insert(TestData.OrganizerB, T0.AddHours(1), itemId: item, action: "event.updated", actorId: "grace");

        Ids(await ListAsync(AdminA, $"?itemType=event&itemId={item}")).ShouldBe([history2, history1]);
        Ids(await ListAsync(AdminA, "?itemType=venue")).ShouldBe([other]);
        Ids(await ListAsync(AdminA, "?actorId=grace")).ShouldBe([deleted, history2]);
        Ids(await ListAsync(AdminA, "?action=event.deleted")).ShouldBe([deleted]);
        Ids(await ListAsync(AdminA, "?action=event.Deleted")).ShouldBeEmpty();
    }

    [Fact]
    public async Task The_time_range_includes_its_start_and_excludes_its_end()
    {
        var atStart = await Insert(TestData.OrganizerA, T0);
        var inside = await Insert(TestData.OrganizerA, T0.AddMinutes(30));
        await Insert(TestData.OrganizerA, T0.AddHours(1));
        await Insert(TestData.OrganizerA, T0.AddMinutes(-1));

        var from = Uri.EscapeDataString("2026-11-01T15:00:00+07:00");
        var to = Uri.EscapeDataString("2026-11-01T09:00:00Z");

        Ids(await ListAsync(AdminA, $"?occurredFrom={from}&occurredTo={to}")).ShouldBe([inside, atStart]);
    }

    [Theory]
    [InlineData("?sort=occurredAt", "sort")]
    [InlineData("?foo=1", "foo")]
    [InlineData("?tenantId=0193f1d2-0000-7000-8000-0000000000ff", "tenantId")]
    [InlineData("?pageSize=101", "PageSize")]
    [InlineData("?pageSize=0", "PageSize")]
    [InlineData("?page=0", "Page")]
    [InlineData("?itemId=not-a-guid", "itemId")]
    [InlineData("?occurredFrom=2026-11-01T08:00:00", "occurredFrom")]
    [InlineData("?occurredFrom=2026-11-01T08:00:00Z&occurredTo=2026-11-01T08:00:00Z", "OccurredTo")]
    [InlineData("?occurredFrom=2026-11-02T08:00:00Z&occurredTo=2026-11-01T08:00:00Z", "OccurredTo")]
    public async Task Invalid_or_unknown_parameters_get_400_naming_them(string query, string field)
    {
        var response = await AdminA.GetAsync($"/api/v1/audit-records{query}");

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var errors = (await ReadJsonAsync(response))["errors"]!.AsObject();
        errors.Select(e => e.Key).ShouldContain(key => string.Equals(key, field, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("itemType", 51)]
    [InlineData("actorId", 101)]
    [InlineData("action", 101)]
    public async Task Over_long_filters_get_400(string parameter, int length)
    {
        var response = await AdminA.GetAsync($"/api/v1/audit-records?{parameter}={new string('x', length)}");

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ReadJsonAsync(response))["errors"]!.AsObject()
            .Select(e => e.Key).ShouldContain(key => string.Equals(key, parameter, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task The_records_of_a_deleted_event_stay_listed()
    {
        var id = (await CreateEventAsync())["id"]!.GetValue<Guid>();
        (await Client.DeleteAsync($"/api/v1/events/{id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var page = await ListAsync(Client, $"?itemId={id}");

        page["data"]!.AsArray().Select(r => r!["action"]!.GetValue<string>()).ShouldBe(["event.deleted", "event.created"]);
    }

    [Fact]
    public async Task Listing_writes_no_record()
    {
        await CreateEventAsync();
        var before = await TestData.CountAuditRecordsAsync(Factory.ConnectionString);

        await ListAsync(AdminA, string.Empty);
        await ListAsync(AdminA, "?action=event.created");

        (await TestData.CountAuditRecordsAsync(Factory.ConnectionString)).ShouldBe(before);
    }

    [Theory]
    [InlineData(TestTokens.EventManager)]
    [InlineData(TestTokens.DoorStaff)]
    public async Task Only_organizer_administrators_may_list(string role)
    {
        await Insert(TestData.OrganizerA, T0);
        var client = ClientFor("not-admin", TestData.OrganizerA, [role]);

        var response = await client.GetAsync("/api/v1/audit-records");

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await response.Content.ReadAsStringAsync()).ShouldNotContain("seed-actor");
    }

    [Fact]
    public async Task Another_organizers_administrator_sees_none_of_these_records()
    {
        await Insert(TestData.OrganizerA, T0);
        var adminB = ClientFor("bob", TestData.OrganizerB, [TestTokens.OrganizerAdmin]);

        var page = await ListAsync(adminB, string.Empty);

        page["data"]!.AsArray().ShouldBeEmpty();
        page["meta"]!["totalCount"]!.GetValue<int>().ShouldBe(0);
    }

    [Fact]
    public async Task A_venues_whole_history_is_listed_newest_first_even_after_it_was_deleted()
    {
        var created = await Client.PostAsJsonAsync("/api/v1/venues", new
        {
            name = "Riverside Hall",
            addressLine1 = "Uferstraße 12",
            city = "Berlin",
            country = "DE",
            timeZone = "Europe/Berlin",
            capacity = 800,
        });
        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        var id = (await ReadJsonAsync(created))["data"]!["id"]!.GetValue<Guid>();
        (await Client.PutAsJsonAsync($"/api/v1/venues/{id}", new
        {
            name = "Riverside Hall",
            addressLine1 = "Uferstraße 12",
            city = "Berlin",
            country = "DE",
            timeZone = "Europe/Berlin",
            capacity = 900,
            version = 1,
        })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Client.DeleteAsync($"/api/v1/venues/{id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var page = await ListAsync(Client, $"?itemType=venue&itemId={id}");

        Actions(page).ShouldBe(["venue.deleted", "venue.updated", "venue.created"]);
        page["data"]!.AsArray().ShouldAllBe(r => r!["itemType"]!.GetValue<string>() == "venue" && r["itemId"]!.GetValue<Guid>() == id);
    }

    [Fact]
    public async Task A_ticket_types_whole_history_is_listed_newest_first_even_after_it_was_deleted()
    {
        var eventId = (await CreateEventAsync())["id"]!.GetValue<Guid>();
        var route = $"/api/v1/events/{eventId}/ticket-types";
        var created = await Client.PostAsJsonAsync(route, new { name = "General admission", price = 25, currency = "EUR", quantity = 100 });
        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        var id = (await ReadJsonAsync(created))["data"]!["id"]!.GetValue<Guid>();
        (await Client.PutAsJsonAsync($"{route}/{id}", new { name = "General admission", price = 30, currency = "EUR", quantity = 100, version = 1 }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Client.DeleteAsync($"{route}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var page = await ListAsync(Client, $"?itemType=ticket-type&itemId={id}");

        Actions(page).ShouldBe(["ticket-type.deleted", "ticket-type.updated", "ticket-type.created"]);
        var priceChange = page["data"]![1]!["changes"]!.AsArray().ShouldHaveSingleItem()!;
        priceChange["field"]!.GetValue<string>().ShouldBe("price");
        priceChange["oldValue"]!.GetValue<string>().ShouldBe("25.00");
        priceChange["newValue"]!.GetValue<string>().ShouldBe("30.00");
        (await ListAsync(Client, $"?itemType=event&itemId={id}"))["data"]!.AsArray().ShouldBeEmpty();
    }

    private static List<string> Actions(JsonNode page) => [.. page["data"]!.AsArray().Select(r => r!["action"]!.GetValue<string>())];

    private Task<Guid> Insert(
        Guid tenant,
        DateTimeOffset occurredAt,
        Guid? id = null,
        Guid? itemId = null,
        string action = "event.updated",
        string actorId = "seed-actor",
        string itemType = "event") =>
        TestData.InsertAuditRecordAsync(Factory.ConnectionString, tenant, occurredAt, actorId, action, itemType, itemId, id);

    private static async Task<JsonNode> ListAsync(HttpClient client, string query)
    {
        var response = await client.GetAsync($"/api/v1/audit-records{query}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await ReadJsonAsync(response);
    }

    private static List<Guid> Ids(JsonNode page) => [.. page["data"]!.AsArray().Select(r => r!["id"]!.GetValue<Guid>())];
}
