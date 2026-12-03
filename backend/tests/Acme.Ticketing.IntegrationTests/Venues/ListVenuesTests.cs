using System.Net;
using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Events;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Venues;

/// <summary>US1-2; contracts/venues-api.md List; FR-204, FR-205, research R47.</summary>
public sealed class ListVenuesTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    private static readonly DateTimeOffset BaseCreated = new(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);

    // IDs whose database order (bytewise) is the order listed here, so the ID tie-break is predictable.
    private static readonly Guid Id1 = Guid.Parse("00000000-0000-7000-8000-000000000001");
    private static readonly Guid Id2 = Guid.Parse("00000000-0000-7000-8000-000000000002");
    private static readonly Guid Id3 = Guid.Parse("00000000-0000-7000-8000-000000000003");
    private static readonly Guid Id4 = Guid.Parse("00000000-0000-7000-8000-000000000004");

    [Fact]
    public async Task The_default_order_is_name_ascending_with_paging_in_meta()
    {
        await InsertSampleAsync();

        var (data, meta) = await ListAsync("/api/v1/venues");

        Names(data).ShouldBe(["Blue Note Club", "City Park Grounds", "Harbour Pavilion", "Riverside Hall"]);
        meta["page"]!.GetValue<int>().ShouldBe(1);
        meta["pageSize"]!.GetValue<int>().ShouldBe(20);
        meta["totalCount"]!.GetValue<int>().ShouldBe(4);
        meta["totalPages"]!.GetValue<int>().ShouldBe(1);
    }

    [Fact]
    public async Task Only_the_callers_organizers_venues_are_listed()
    {
        await InsertSampleAsync();
        await TestData.InsertVenueAsync(Factory.ConnectionString, TestData.OrganizerB, name: "Foreign Hall");

        var (data, meta) = await ListAsync("/api/v1/venues");

        Names(data).ShouldNotContain("Foreign Hall");
        meta["totalCount"]!.GetValue<int>().ShouldBe(4);
    }

    [Theory]
    [InlineData("hall", "Riverside Hall")]
    [InlineData("  NOTE ", "Blue Note Club")]
    [InlineData("pAvIlIoN", "Harbour Pavilion")]
    public async Task The_name_filter_is_a_trimmed_case_insensitive_contains(string filter, string expected)
    {
        await InsertSampleAsync();

        var (data, _) = await ListAsync($"/api/v1/venues?name={Uri.EscapeDataString(filter)}");

        Names(data).ShouldBe([expected]);
    }

    [Fact]
    public async Task The_city_filter_is_an_exact_match_ignoring_case()
    {
        await InsertSampleAsync();
        await TestData.InsertVenueAsync(Factory.ConnectionString, name: "Mitte Loft", city: "Berlin-Mitte");

        var (data, meta) = await ListAsync("/api/v1/venues?city=BERLIN");

        Names(data).ShouldBe(["City Park Grounds", "Riverside Hall"]);
        meta["totalCount"]!.GetValue<int>().ShouldBe(2);
    }

    [Fact]
    public async Task The_country_filter_ignores_case()
    {
        await InsertSampleAsync();

        var (data, _) = await ListAsync("/api/v1/venues?country=nl");

        Names(data).ShouldBe(["Blue Note Club"]);
    }

    [Theory]
    [InlineData("name", new[] { "Blue Note Club", "City Park Grounds", "Harbour Pavilion", "Riverside Hall" })]
    [InlineData("-name", new[] { "Riverside Hall", "Harbour Pavilion", "City Park Grounds", "Blue Note Club" })]
    [InlineData("createdAt", new[] { "Riverside Hall", "Blue Note Club", "City Park Grounds", "Harbour Pavilion" })]
    [InlineData("-createdAt", new[] { "Harbour Pavilion", "City Park Grounds", "Blue Note Club", "Riverside Hall" })]
    public async Task Each_sort_field_works_in_both_directions(string sort, string[] expected)
    {
        await InsertSampleAsync();

        var (data, _) = await ListAsync($"/api/v1/venues?sort={sort}");

        Names(data).ShouldBe(expected);
    }

    [Theory]
    [InlineData("city", new[] { "Blue Note Club", "Riverside Hall", "City Park Grounds", "Harbour Pavilion" })]
    [InlineData("-city", new[] { "Harbour Pavilion", "Riverside Hall", "City Park Grounds", "Blue Note Club" })]
    public async Task Sorting_by_city_breaks_ties_by_id_ascending_in_both_directions(string sort, string[] expected)
    {
        await InsertSampleAsync();

        var (data, _) = await ListAsync($"/api/v1/venues?sort={sort}");

        Names(data).ShouldBe(expected);
    }

    [Theory]
    [InlineData("createdAt", new[] { "Same time A", "Same time B", "Later" })]
    [InlineData("-createdAt", new[] { "Later", "Same time A", "Same time B" })]
    public async Task Sorting_by_created_time_breaks_ties_by_id_ascending_in_both_directions(string sort, string[] expected)
    {
        // Inserted in reverse ID order, so the result order comes from the tie-break, not from insertion (FR-205).
        await TestData.InsertVenueAsync(Factory.ConnectionString, name: "Same time B", createdAt: BaseCreated, id: Id2);
        await TestData.InsertVenueAsync(Factory.ConnectionString, name: "Same time A", createdAt: BaseCreated, id: Id1);
        await TestData.InsertVenueAsync(Factory.ConnectionString, name: "Later", createdAt: BaseCreated.AddMinutes(1), id: Id3);

        var (data, _) = await ListAsync($"/api/v1/venues?sort={sort}");

        Names(data).ShouldBe(expected);
    }

    [Fact]
    public async Task A_page_beyond_the_last_is_empty_with_correct_meta()
    {
        await InsertSampleAsync();

        var (data, meta) = await ListAsync("/api/v1/venues?page=3&pageSize=2");

        data.ShouldBeEmpty();
        meta["page"]!.GetValue<int>().ShouldBe(3);
        meta["pageSize"]!.GetValue<int>().ShouldBe(2);
        meta["totalCount"]!.GetValue<int>().ShouldBe(4);
        meta["totalPages"]!.GetValue<int>().ShouldBe(2);
    }

    [Fact]
    public async Task Pages_do_not_repeat_venues()
    {
        await InsertSampleAsync();

        var (first, _) = await ListAsync("/api/v1/venues?pageSize=3");
        var (second, _) = await ListAsync("/api/v1/venues?pageSize=3&page=2");

        Names(first).Concat(Names(second)).Distinct().Count().ShouldBe(4);
    }

    [Theory]
    [InlineData("pageSize=0", "pageSize")]
    [InlineData("pageSize=101", "pageSize")]
    [InlineData("page=0", "page")]
    [InlineData("sort=capacity", "sort")]
    [InlineData("sort=-password", "sort")]
    [InlineData("country=DEU", "country")]
    [InlineData("foo=1", "foo")]
    public async Task Invalid_parameters_return_400_naming_them(string query, string field)
    {
        var response = await Client.GetAsync($"/api/v1/venues?{query}");

        (await CreateEventTests.ShouldBeValidationProblemAsync(response))[field].ShouldNotBeNull();
    }

    /// <summary>Riverside Hall (Berlin) and City Park Grounds (Berlin) share a city; Id2 &lt; Id3 decides their order.</summary>
    private async Task InsertSampleAsync()
    {
        await TestData.InsertVenueAsync(Factory.ConnectionString, name: "Riverside Hall", city: "Berlin", createdAt: BaseCreated, id: Id2);
        await TestData.InsertVenueAsync(Factory.ConnectionString, name: "Blue Note Club", city: "Amsterdam", country: "NL", timeZone: "Europe/Amsterdam", createdAt: BaseCreated.AddMinutes(1), id: Id1);
        await TestData.InsertVenueAsync(Factory.ConnectionString, name: "City Park Grounds", city: "Berlin", createdAt: BaseCreated.AddMinutes(2), id: Id3);
        await TestData.InsertVenueAsync(Factory.ConnectionString, name: "Harbour Pavilion", city: "Hamburg", createdAt: BaseCreated.AddMinutes(3), id: Id4);
    }

    private async Task<(JsonArray Data, JsonNode Meta)> ListAsync(string url)
    {
        var response = await Client.GetAsync(url);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var body = await ReadJsonAsync(response);
        return (body["data"]!.AsArray(), body["meta"]!);
    }

    private static List<string> Names(JsonArray data) => [.. data.Select(v => v!["name"]!.GetValue<string>())];
}
