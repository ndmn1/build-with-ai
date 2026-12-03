using System.Net;
using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.TicketTypes;

/// <summary>US3-2, FR-218, API-09 (contracts/ticket-types-api.md "List").</summary>
public sealed class ListTicketTypesTests(ApiFactory factory) : TicketTypeTestBase(factory)
{
    private static readonly Guid Low = Guid.Parse("0193f1d2-0000-7000-8000-00000000b001");
    private static readonly Guid Mid = Guid.Parse("0193f1d2-0000-7000-8000-00000000b002");
    private static readonly Guid High = Guid.Parse("0193f1d2-0000-7000-8000-00000000b003");

    [Fact]
    public async Task Only_the_events_ticket_types_are_listed_cheapest_first_with_tickets_offered()
    {
        var eventId = await InsertEventAsync();
        var other = await InsertEventAsync();
        await InsertTicketTypeAsync(eventId, name: "VIP", price: 80.00m, quantity: 50);
        await InsertTicketTypeAsync(eventId, name: "General admission", price: 25.00m, quantity: 300);
        await InsertTicketTypeAsync(eventId, name: "Balcony", price: 50.00m, quantity: 100);
        await InsertTicketTypeAsync(other, name: "Other", price: 1.00m, quantity: 999);

        var page = await ListAsync(eventId, string.Empty);

        Names(page).ShouldBe(["General admission", "Balcony", "VIP"]);
        var meta = page["meta"]!;
        meta["page"]!.GetValue<int>().ShouldBe(1);
        meta["pageSize"]!.GetValue<int>().ShouldBe(20);
        meta["totalCount"]!.GetValue<int>().ShouldBe(3);
        meta["totalPages"]!.GetValue<int>().ShouldBe(1);
        meta["ticketsOffered"]!.GetValue<long>().ShouldBe(450);
    }

    [Fact]
    public async Task Tickets_offered_counts_every_page()
    {
        var eventId = await InsertEventAsync();
        for (var i = 1; i <= 5; i++)
        {
            await InsertTicketTypeAsync(eventId, name: $"Type {i}", price: i, quantity: 10 * i);
        }

        var second = await ListAsync(eventId, "?page=2&pageSize=2");

        Names(second).ShouldBe(["Type 3", "Type 4"]);
        second["meta"]!["totalCount"]!.GetValue<int>().ShouldBe(5);
        second["meta"]!["totalPages"]!.GetValue<int>().ShouldBe(3);
        second["meta"]!["ticketsOffered"]!.GetValue<long>().ShouldBe(150);
    }

    [Fact]
    public async Task A_page_beyond_the_last_is_empty_with_correct_meta()
    {
        var eventId = await InsertEventAsync();
        await InsertTicketTypeAsync(eventId, name: "Only", quantity: 7);

        var page = await ListAsync(eventId, "?page=9");

        page["data"]!.AsArray().ShouldBeEmpty();
        page["meta"]!["page"]!.GetValue<int>().ShouldBe(9);
        page["meta"]!["totalCount"]!.GetValue<int>().ShouldBe(1);
        page["meta"]!["ticketsOffered"]!.GetValue<long>().ShouldBe(7);
    }

    [Fact]
    public async Task An_event_without_ticket_types_lists_nothing_and_offers_zero()
    {
        var eventId = await InsertEventAsync();

        var page = await ListAsync(eventId, string.Empty);

        page["data"]!.AsArray().ShouldBeEmpty();
        page["meta"]!["totalCount"]!.GetValue<int>().ShouldBe(0);
        page["meta"]!["totalPages"]!.GetValue<int>().ShouldBe(0);
        page["meta"]!["ticketsOffered"]!.GetValue<long>().ShouldBe(0);
    }

    [Fact]
    public async Task Price_sorts_both_ways_with_the_id_tie_break()
    {
        var eventId = await InsertEventAsync();
        await InsertTicketTypeAsync(eventId, name: "High", price: 30.00m, id: High);
        await InsertTicketTypeAsync(eventId, name: "Mid", price: 10.00m, id: Mid);
        await InsertTicketTypeAsync(eventId, name: "Low", price: 10.00m, id: Low);

        Ids(await ListAsync(eventId, "?sort=price")).ShouldBe([Low, Mid, High]);
        Ids(await ListAsync(eventId, "?sort=-price")).ShouldBe([High, Low, Mid]);
    }

    [Fact]
    public async Task Name_sorts_both_ways_with_the_id_tie_break()
    {
        var eventId = await InsertEventAsync();
        await InsertTicketTypeAsync(eventId, name: "Beta", id: High);
        await InsertTicketTypeAsync(eventId, name: "Alpha", id: Mid);
        await InsertTicketTypeAsync(eventId, name: "Gamma", id: Low);

        Ids(await ListAsync(eventId, "?sort=name")).ShouldBe([Mid, High, Low]);
        Ids(await ListAsync(eventId, "?sort=-name")).ShouldBe([Low, High, Mid]);
    }

    [Fact]
    public async Task Sales_start_sorts_with_missing_starts_last_ascending_and_first_descending()
    {
        var eventId = await InsertEventAsync();
        var soon = DateTimeOffset.UtcNow.AddDays(1);
        await InsertTicketTypeAsync(eventId, name: "None", salesStartsAt: null, id: Low);
        await InsertTicketTypeAsync(eventId, name: "Later", salesStartsAt: soon.AddDays(1), id: Mid);
        await InsertTicketTypeAsync(eventId, name: "Sooner", salesStartsAt: soon, id: High);

        Ids(await ListAsync(eventId, "?sort=salesStartsAt")).ShouldBe([High, Mid, Low]);
        Ids(await ListAsync(eventId, "?sort=-salesStartsAt")).ShouldBe([Low, Mid, High]);
    }

    [Fact]
    public async Task Created_time_sorts_both_ways_with_the_id_tie_break()
    {
        var eventId = await InsertEventAsync();
        var t0 = DateTimeOffset.UtcNow.AddDays(-1);
        await TestData.InsertTicketTypeAsync(Factory.ConnectionString, eventId, name: "Second", createdAt: t0.AddMinutes(1), id: High);
        await TestData.InsertTicketTypeAsync(Factory.ConnectionString, eventId, name: "First", createdAt: t0, id: Mid);
        await TestData.InsertTicketTypeAsync(Factory.ConnectionString, eventId, name: "Also first", createdAt: t0, id: Low);

        Ids(await ListAsync(eventId, "?sort=createdAt")).ShouldBe([Low, Mid, High]);
        Ids(await ListAsync(eventId, "?sort=-createdAt")).ShouldBe([High, Low, Mid]);
    }

    [Theory]
    [InlineData("?foo=1", "foo")]
    [InlineData("?name=vip", "name")]
    [InlineData("?sort=quantity", "sort")]
    [InlineData("?sort=-", "sort")]
    [InlineData("?pageSize=0", "pageSize")]
    [InlineData("?pageSize=101", "pageSize")]
    [InlineData("?page=0", "page")]
    public async Task An_invalid_or_unknown_parameter_gets_400_naming_it(string query, string field)
    {
        var eventId = await InsertEventAsync();

        var response = await Client.GetAsync($"{Route(eventId)}{query}");

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ReadJsonAsync(response))["errors"]![field].ShouldNotBeNull();
    }

    [Fact]
    public async Task An_unknown_deleted_or_other_organizers_event_is_not_found()
    {
        var deleted = await TestData.InsertEventAsync(Factory.ConnectionString, isDeleted: true);
        var foreign = await InsertEventAsync(tenantId: TestData.OrganizerB);
        await InsertTicketTypeAsync(foreign, tenantId: TestData.OrganizerB);

        (await Client.GetAsync(Route(Guid.CreateVersion7()))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Client.GetAsync(Route(deleted))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Client.GetAsync(Route(foreign))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    private async Task<JsonNode> ListAsync(Guid eventId, string query)
    {
        var response = await Client.GetAsync($"{Route(eventId)}{query}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await ReadJsonAsync(response);
    }

    private static List<string> Names(JsonNode page) =>
        [.. page["data"]!.AsArray().Select(t => t!["name"]!.GetValue<string>())];

    private static List<Guid> Ids(JsonNode page) =>
        [.. page["data"]!.AsArray().Select(t => t!["id"]!.GetValue<Guid>())];
}
