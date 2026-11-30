using System.Net;
using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Events;

/// <summary>US3-1 to US3-5 and edge cases; contracts/events-api.md List; FR-025, FR-026.</summary>
public sealed class ListEventsTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    private static readonly DateTimeOffset BaseStart = new(2030, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Defaults_return_the_first_20_with_paging_in_meta()
    {
        await InsertManyAsync(25);

        var (data, meta) = await ListAsync("/api/v1/events");

        data.Count.ShouldBe(20);
        meta["page"]!.GetValue<int>().ShouldBe(1);
        meta["pageSize"]!.GetValue<int>().ShouldBe(20);
        meta["totalCount"]!.GetValue<int>().ShouldBe(25);
        meta["totalPages"]!.GetValue<int>().ShouldBe(2);
    }

    [Fact]
    public async Task Page_2_returns_the_rest_without_repeats()
    {
        await InsertManyAsync(25);

        var (first, _) = await ListAsync("/api/v1/events");
        var (second, meta) = await ListAsync("/api/v1/events?page=2");

        second.Count.ShouldBe(5);
        meta["page"]!.GetValue<int>().ShouldBe(2);
        Ids(first).Intersect(Ids(second)).ShouldBeEmpty();
        Ids(first).Concat(Ids(second)).Distinct().Count().ShouldBe(25);
    }

    [Fact]
    public async Task A_page_beyond_the_last_is_empty_with_correct_meta()
    {
        await InsertManyAsync(25);

        var (data, meta) = await ListAsync("/api/v1/events?page=9");

        data.ShouldBeEmpty();
        meta["page"]!.GetValue<int>().ShouldBe(9);
        meta["totalCount"]!.GetValue<int>().ShouldBe(25);
        meta["totalPages"]!.GetValue<int>().ShouldBe(2);
    }

    [Theory]
    [InlineData(20)]
    [InlineData(100)]
    public async Task The_largest_page_number_is_empty_with_correct_meta_not_an_overflow(int pageSize)
    {
        await InsertManyAsync(3);

        var (data, meta) = await ListAsync($"/api/v1/events?page={int.MaxValue}&pageSize={pageSize}");

        data.ShouldBeEmpty();
        meta["page"]!.GetValue<int>().ShouldBe(int.MaxValue);
        meta["pageSize"]!.GetValue<int>().ShouldBe(pageSize);
        meta["totalCount"]!.GetValue<int>().ShouldBe(3);
        meta["totalPages"]!.GetValue<int>().ShouldBe(1);
    }

    [Fact]
    public async Task No_match_returns_an_empty_list_with_zero_pages()
    {
        await InsertManyAsync(3);

        var (data, meta) = await ListAsync("/api/v1/events?title=nothing-matches-this");

        data.ShouldBeEmpty();
        meta["totalCount"]!.GetValue<int>().ShouldBe(0);
        meta["totalPages"]!.GetValue<int>().ShouldBe(0);
    }

    [Fact]
    public async Task Title_filter_is_a_trimmed_case_insensitive_contains()
    {
        await TestData.InsertEventAsync(Factory.ConnectionString, title: "Spring Jazz Night", startsAt: BaseStart);
        await TestData.InsertEventAsync(Factory.ConnectionString, title: "JAZZ brunch", startsAt: BaseStart.AddDays(1));
        await TestData.InsertEventAsync(Factory.ConnectionString, title: "Rock Night", startsAt: BaseStart.AddDays(2));

        var (data, meta) = await ListAsync("/api/v1/events?title=%20%20jazz%20");

        Titles(data).ShouldBe(["Spring Jazz Night", "JAZZ brunch"]);
        meta["totalCount"]!.GetValue<int>().ShouldBe(2);
    }

    [Fact]
    public async Task Start_range_is_inclusive()
    {
        for (var day = 0; day < 5; day++)
        {
            await TestData.InsertEventAsync(Factory.ConnectionString, title: $"Day {day}", startsAt: BaseStart.AddDays(day));
        }

        var from = Uri.EscapeDataString(BaseStart.AddDays(1).ToOffset(TimeSpan.FromHours(7)).ToString("O"));
        var to = Uri.EscapeDataString(BaseStart.AddDays(3).ToString("O"));
        var (data, _) = await ListAsync($"/api/v1/events?startsFrom={from}&startsTo={to}");

        Titles(data).ShouldBe(["Day 1", "Day 2", "Day 3"]);
    }

    [Theory]
    [InlineData("title", new[] { "Alpha", "Bravo", "Charlie" })]
    [InlineData("-title", new[] { "Charlie", "Bravo", "Alpha" })]
    [InlineData("startsAt", new[] { "Bravo", "Charlie", "Alpha" })]
    [InlineData("-startsAt", new[] { "Alpha", "Charlie", "Bravo" })]
    [InlineData("createdAt", new[] { "Charlie", "Alpha", "Bravo" })]
    [InlineData("-createdAt", new[] { "Bravo", "Alpha", "Charlie" })]
    public async Task Each_sort_field_orders_the_results(string sort, string[] expected)
    {
        var created = DateTimeOffset.UtcNow.AddDays(-10);
        await TestData.InsertEventAsync(Factory.ConnectionString, title: "Alpha", startsAt: BaseStart.AddDays(3), createdAt: created.AddDays(2));
        await TestData.InsertEventAsync(Factory.ConnectionString, title: "Bravo", startsAt: BaseStart.AddDays(1), createdAt: created.AddDays(3));
        await TestData.InsertEventAsync(Factory.ConnectionString, title: "Charlie", startsAt: BaseStart.AddDays(2), createdAt: created.AddDays(1));

        var (data, _) = await ListAsync($"/api/v1/events?sort={sort}");

        Titles(data).ShouldBe(expected);
    }

    [Fact]
    public async Task Identical_sort_keys_are_ordered_by_id_ascending_and_stable()
    {
        for (var i = 0; i < 6; i++)
        {
            await TestData.InsertEventAsync(Factory.ConnectionString, title: "Same", startsAt: BaseStart, id: Guid.NewGuid());
        }

        var (first, _) = await ListAsync("/api/v1/events?sort=title&pageSize=3");
        var (second, _) = await ListAsync("/api/v1/events?sort=title&pageSize=3&page=2");
        var (repeat, _) = await ListAsync("/api/v1/events?sort=title&pageSize=3");

        var ids = Ids(first).Concat(Ids(second)).Select(id => id.ToString()).ToList();
        ids.ShouldBe(ids.Order(StringComparer.Ordinal).ToList());
        Ids(repeat).ShouldBe(Ids(first));
    }

    /// <summary>
    /// US3-3: title filter, start range and sort applied together in one database query. Two matches share
    /// a start, so the ID tie-break (always ascending) decides their order in both directions.
    /// </summary>
    [Theory]
    [InlineData("startsAt", new[] { "Jazz Early", "Jazz Tie Y", "Jazz Tie X", "JAZZ Last" })]
    [InlineData("-startsAt", new[] { "JAZZ Last", "Jazz Tie Y", "Jazz Tie X", "Jazz Early" })]
    public async Task Title_filter_start_range_and_sort_combine_with_a_stable_tie_break(string sort, string[] expected)
    {
        var tieFirst = Guid.Parse("0193f1d2-0000-7000-8000-0000000000a1");
        var tieSecond = Guid.Parse("0193f1d2-0000-7000-8000-0000000000a2");
        await TestData.InsertEventAsync(Factory.ConnectionString, title: "Jazz Before", startsAt: BaseStart);
        await TestData.InsertEventAsync(Factory.ConnectionString, title: "Jazz Early", startsAt: BaseStart.AddDays(1));
        await TestData.InsertEventAsync(Factory.ConnectionString, title: "Jazz Tie X", startsAt: BaseStart.AddDays(2), id: tieSecond);
        await TestData.InsertEventAsync(Factory.ConnectionString, title: "Jazz Tie Y", startsAt: BaseStart.AddDays(2), id: tieFirst);
        await TestData.InsertEventAsync(Factory.ConnectionString, title: "Rock Inside", startsAt: BaseStart.AddDays(3));
        await TestData.InsertEventAsync(Factory.ConnectionString, title: "JAZZ Last", startsAt: BaseStart.AddDays(4));
        await TestData.InsertEventAsync(Factory.ConnectionString, title: "Jazz After", startsAt: BaseStart.AddDays(5));

        var from = Uri.EscapeDataString(BaseStart.AddDays(1).ToString("O"));
        var to = Uri.EscapeDataString(BaseStart.AddDays(4).ToOffset(TimeSpan.FromHours(7)).ToString("O"));
        var url = $"/api/v1/events?title=jazz&startsFrom={from}&startsTo={to}&sort={sort}";

        var (data, meta) = await ListAsync(url);
        var (repeat, _) = await ListAsync(url);

        Titles(data).ShouldBe(expected);
        meta["totalCount"]!.GetValue<int>().ShouldBe(4);
        meta["totalPages"]!.GetValue<int>().ShouldBe(1);
        Ids(repeat).ShouldBe(Ids(data));
    }

    [Fact]
    public async Task Deleted_and_other_organizers_events_are_neither_listed_nor_counted()
    {
        var visible = await TestData.InsertEventAsync(Factory.ConnectionString, title: "Visible");
        await TestData.InsertEventAsync(Factory.ConnectionString, title: "Deleted", isDeleted: true);
        await TestData.InsertEventAsync(Factory.ConnectionString, title: "Foreign", tenantId: TestData.OtherTenantId);

        var (data, meta) = await ListAsync("/api/v1/events");

        Ids(data).ShouldBe([visible]);
        meta["totalCount"]!.GetValue<int>().ShouldBe(1);
    }

    [Theory]
    [InlineData("page=0", "page")]
    [InlineData("page=abc", "page")]
    [InlineData("pageSize=0", "pageSize")]
    [InlineData("pageSize=101", "pageSize")]
    [InlineData("pageSize=500", "pageSize")]
    [InlineData("sort=password", "sort")]
    [InlineData("sort=-", "sort")]
    [InlineData("foo=1", "foo")]
    [InlineData("startsFrom=2030-03-01T19:00:00", "startsFrom")]
    [InlineData("startsFrom=2030-03-02T00:00:00Z&startsTo=2030-03-01T00:00:00Z", "startsFrom")]
    [InlineData("title=" + "x", null)]
    public async Task Invalid_parameters_return_400_naming_the_parameter(string queryString, string? field)
    {
        var response = await Client.GetAsync($"/api/v1/events?{queryString}");

        if (field is null)
        {
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
            return;
        }

        var errors = await CreateEventTests.ShouldBeValidationProblemAsync(response);
        errors[field].ShouldNotBeNull(errors.ToJsonString());
    }

    [Fact]
    public async Task A_title_filter_over_200_characters_returns_400()
    {
        var response = await Client.GetAsync($"/api/v1/events?title={new string('x', 201)}");

        (await CreateEventTests.ShouldBeValidationProblemAsync(response))["title"].ShouldNotBeNull();
    }

    private async Task InsertManyAsync(int count)
    {
        for (var i = 0; i < count; i++)
        {
            await TestData.InsertEventAsync(Factory.ConnectionString, title: $"Event {i:D2}", startsAt: BaseStart.AddHours(i));
        }
    }

    private async Task<(JsonArray Data, JsonObject Meta)> ListAsync(string url)
    {
        var response = await Client.GetAsync(url);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var body = await ReadJsonAsync(response);
        return (body["data"]!.AsArray(), body["meta"]!.AsObject());
    }

    private static List<Guid> Ids(JsonArray data) => [.. data.Select(e => e!["id"]!.GetValue<Guid>())];

    private static List<string> Titles(JsonArray data) => [.. data.Select(e => e!["title"]!.GetValue<string>())];
}
