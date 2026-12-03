using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Events;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using static Acme.Ticketing.IntegrationTests.Infrastructure.VenueTestHelpers;

namespace Acme.Ticketing.IntegrationTests.Venues;

/// <summary>US1-1, US1-4, US1-7; contracts/venues-api.md Create; FR-201–FR-203, research R41, R42.</summary>
public sealed class CreateVenueTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    public const string DuplicateDetail = "A venue with this name already exists.";

    [Fact]
    public async Task Create_returns_201_with_location_and_normalized_country_and_time_zone()
    {
        var response = await Client.PostAsJsonAsync("/api/v1/venues", VenueBody(country: "de", timeZone: "europe/berlin"));

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var body = await ReadJsonAsync(response);
        body["meta"]!.AsObject().Count.ShouldBe(0);
        var data = body["data"]!;
        var id = data["id"]!.GetValue<Guid>();
        response.Headers.Location!.AbsolutePath.ShouldBe($"/api/v1/venues/{id}");
        data["name"]!.GetValue<string>().ShouldBe("Riverside Hall");
        data["addressLine1"]!.GetValue<string>().ShouldBe("Uferstraße 12");
        data["addressLine2"].ShouldBeNull();
        data["city"]!.GetValue<string>().ShouldBe("Berlin");
        data["region"].ShouldBeNull();
        data["postalCode"]!.GetValue<string>().ShouldBe("10115");
        data["country"]!.GetValue<string>().ShouldBe("DE");
        data["timeZone"]!.GetValue<string>().ShouldBe("Europe/Berlin");
        data["capacity"]!.GetValue<int>().ShouldBe(800);
        data["version"]!.GetValue<long>().ShouldBe(1);
        data["createdBy"]!.GetValue<string>().ShouldBe(DefaultUserId);
        data["updatedBy"]!.GetValue<string>().ShouldBe(DefaultUserId);
        data["createdAt"]!.GetValue<string>().ShouldEndWith("Z");
        data.AsObject().ContainsKey("tenantId").ShouldBeFalse();
    }

    [Fact]
    public async Task Text_is_trimmed_and_blank_optional_fields_become_null()
    {
        var response = await Client.PostAsJsonAsync("/api/v1/venues", VenueBody(
            name: "  Blue Note Club ",
            addressLine2: "   ",
            region: " ",
            postalCode: "  ",
            city: " Amsterdam ",
            country: " nl ",
            timeZone: "Europe/Amsterdam"));

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var data = (await ReadJsonAsync(response))["data"]!;
        data["name"]!.GetValue<string>().ShouldBe("Blue Note Club");
        data["city"]!.GetValue<string>().ShouldBe("Amsterdam");
        data["country"]!.GetValue<string>().ShouldBe("NL");
        data["addressLine2"].ShouldBeNull();
        data["region"].ShouldBeNull();
        data["postalCode"].ShouldBeNull();
    }

    [Fact]
    public async Task Client_supplied_server_fields_are_ignored_and_the_tenant_comes_from_the_credential()
    {
        var clientId = Guid.NewGuid();
        var response = await Client.PostAsJsonAsync("/api/v1/venues", new
        {
            id = clientId,
            version = 7,
            tenantId = TestData.OrganizerB,
            name = "Riverside Hall",
            addressLine1 = "Uferstraße 12",
            city = "Berlin",
            country = "DE",
            timeZone = "Europe/Berlin",
            capacity = 800,
        });

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var data = (await ReadJsonAsync(response))["data"]!;
        var id = data["id"]!.GetValue<Guid>();
        id.ShouldNotBe(clientId);
        data["version"]!.GetValue<long>().ShouldBe(1);
        var tenants = await QueryAsync(Factory.ConnectionString, "SELECT tenant_id FROM venues WHERE id = @id", r => r.GetGuid(0), ("id", id));
        tenants.ShouldBe([TestData.OrganizerA]);
    }

    [Theory]
    [InlineData("UTC", "UTC")]
    [InlineData("america/new_york", "America/New_York")]
    [InlineData("ASIA/HO_CHI_MINH", "Asia/Ho_Chi_Minh")]
    public async Task Time_zones_are_returned_in_their_canonical_spelling(string input, string expected)
    {
        var response = await Client.PostAsJsonAsync("/api/v1/venues", VenueBody(timeZone: input));

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await ReadJsonAsync(response))["data"]!["timeZone"]!.GetValue<string>().ShouldBe(expected);
    }

    [Fact]
    public async Task A_name_that_differs_only_in_case_and_spaces_returns_409()
    {
        (await Client.PostAsJsonAsync("/api/v1/venues", VenueBody(name: "Main Hall"))).StatusCode.ShouldBe(HttpStatusCode.Created);

        var response = await Client.PostAsJsonAsync("/api/v1/venues", VenueBody(name: " main hall "));

        await ShouldBeConflictAsync(response, DuplicateDetail);
        (await TestData.CountRowsAsync(Factory.ConnectionString, "venues")).ShouldBe(1);
    }

    [Fact]
    public async Task Another_organizer_may_use_the_same_name()
    {
        await TestData.InsertVenueAsync(Factory.ConnectionString, TestData.OrganizerB, name: "Main Hall");

        var response = await Client.PostAsJsonAsync("/api/v1/venues", VenueBody(name: "Main Hall"));

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Two_parallel_creates_with_the_same_name_give_one_201_and_one_409()
    {
        var responses = await Task.WhenAll(
            Client.PostAsJsonAsync("/api/v1/venues", VenueBody(name: "Race Hall")),
            Client.PostAsJsonAsync("/api/v1/venues", VenueBody(name: "race hall")));

        responses.Select(r => r.StatusCode).ShouldBe([HttpStatusCode.Created, HttpStatusCode.Conflict], ignoreOrder: true);
        await ShouldBeConflictAsync(responses.Single(r => r.StatusCode == HttpStatusCode.Conflict), DuplicateDetail);
        (await TestData.CountRowsAsync(Factory.ConnectionString, "venues")).ShouldBe(1);
    }

    [Fact]
    public async Task Each_invalid_field_gets_its_own_error_key()
    {
        var response = await Client.PostAsJsonAsync("/api/v1/venues", VenueBody(
            name: "  ",
            addressLine1: null,
            addressLine2: new string('a', 201),
            city: new string('c', 101),
            region: new string('r', 101),
            postalCode: new string('p', 21),
            country: "XX",
            timeZone: "Mars/Base",
            capacity: 0));

        var errors = await CreateEventTests.ShouldBeValidationProblemAsync(response);
        foreach (var field in new[] { "name", "addressLine1", "addressLine2", "city", "region", "postalCode", "country", "timeZone", "capacity" })
        {
            errors[field].ShouldNotBeNull($"{field} missing from {errors.ToJsonString()}");
        }

        (await TestData.CountRowsAsync(Factory.ConnectionString, "venues")).ShouldBe(0);
    }

    [Fact]
    public async Task Missing_required_fields_are_each_reported()
    {
        var response = await Client.PostAsJsonAsync("/api/v1/venues", new { });

        var errors = await CreateEventTests.ShouldBeValidationProblemAsync(response);
        foreach (var field in new[] { "name", "addressLine1", "city", "country", "timeZone", "capacity" })
        {
            errors[field].ShouldNotBeNull($"{field} missing from {errors.ToJsonString()}");
        }

        errors.ContainsKey("addressLine2").ShouldBeFalse();
        errors.ContainsKey("region").ShouldBeFalse();
        errors.ContainsKey("postalCode").ShouldBeFalse();
    }

    [Theory]
    [InlineData("D")]
    [InlineData("DEU")]
    [InlineData("")]
    public async Task Country_must_be_an_assigned_two_letter_code(string country)
    {
        var response = await Client.PostAsJsonAsync("/api/v1/venues", VenueBody(country: country));

        (await CreateEventTests.ShouldBeValidationProblemAsync(response))["country"].ShouldNotBeNull();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1_000_001)]
    public async Task Capacity_out_of_range_returns_400(int capacity)
    {
        var response = await Client.PostAsJsonAsync("/api/v1/venues", VenueBody(capacity: capacity));

        (await CreateEventTests.ShouldBeValidationProblemAsync(response))["capacity"].ShouldNotBeNull();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1_000_000)]
    public async Task Capacity_bounds_are_accepted(int capacity)
    {
        var response = await Client.PostAsJsonAsync("/api/v1/venues", VenueBody(capacity: capacity));

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await ReadJsonAsync(response))["data"]!["capacity"]!.GetValue<int>().ShouldBe(capacity);
    }

    [Fact]
    public async Task A_200_character_name_is_accepted_and_201_is_refused()
    {
        (await Client.PostAsJsonAsync("/api/v1/venues", VenueBody(name: new string('n', 200)))).StatusCode.ShouldBe(HttpStatusCode.Created);

        var response = await Client.PostAsJsonAsync("/api/v1/venues", VenueBody(name: new string('m', 201)));

        (await CreateEventTests.ShouldBeValidationProblemAsync(response))["name"].ShouldNotBeNull();
    }

    internal static async Task ShouldBeConflictAsync(HttpResponseMessage response, string detail)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        problem["status"]!.GetValue<int>().ShouldBe(409);
        problem["detail"]!.GetValue<string>().ShouldBe(detail);
    }
}
