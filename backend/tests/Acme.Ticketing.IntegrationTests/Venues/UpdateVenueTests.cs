using System.Net;
using System.Net.Http.Json;
using Acme.Ticketing.IntegrationTests.Events;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using static Acme.Ticketing.IntegrationTests.Infrastructure.VenueTestHelpers;

namespace Acme.Ticketing.IntegrationTests.Venues;

/// <summary>US1-3; contracts/venues-api.md Update; FR-206, research R45.</summary>
public sealed class UpdateVenueTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    public const string StaleDetail = "The venue was changed by someone else. Fetch it again and retry.";

    [Fact]
    public async Task Update_replaces_every_field_and_returns_the_next_version()
    {
        var created = await Client.CreateVenueAsync();
        var id = created["id"]!.GetValue<Guid>();

        var response = await Client.PutAsJsonAsync($"/api/v1/venues/{id}", new
        {
            name = " Riverside Hall East ",
            addressLine1 = "Uferstraße 14",
            addressLine2 = "Hof 2",
            city = "Berlin",
            region = "Berlin",
            postalCode = "10117",
            country = "de",
            timeZone = "europe/berlin",
            capacity = 900,
            version = 1,
        });

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var data = (await ReadJsonAsync(response))["data"]!;
        data["name"]!.GetValue<string>().ShouldBe("Riverside Hall East");
        data["addressLine2"]!.GetValue<string>().ShouldBe("Hof 2");
        data["region"]!.GetValue<string>().ShouldBe("Berlin");
        data["postalCode"]!.GetValue<string>().ShouldBe("10117");
        data["country"]!.GetValue<string>().ShouldBe("DE");
        data["timeZone"]!.GetValue<string>().ShouldBe("Europe/Berlin");
        data["capacity"]!.GetValue<int>().ShouldBe(900);
        data["version"]!.GetValue<long>().ShouldBe(2);
        data["createdAt"]!.GetValue<string>().ShouldBe(created["createdAt"]!.GetValue<string>());

        var fetched = (await ReadJsonAsync(await Client.GetAsync($"/api/v1/venues/{id}")))["data"]!;
        fetched["version"]!.GetValue<long>().ShouldBe(2);
        fetched["capacity"]!.GetValue<int>().ShouldBe(900);
    }

    [Fact]
    public async Task A_stale_version_returns_409_and_changes_nothing()
    {
        var id = (await Client.CreateVenueAsync())["id"]!.GetValue<Guid>();
        (await Client.PutAsJsonAsync($"/api/v1/venues/{id}", VenueUpdateBody(1, capacity: 700))).StatusCode.ShouldBe(HttpStatusCode.OK);

        var response = await Client.PutAsJsonAsync($"/api/v1/venues/{id}", VenueUpdateBody(1, name: "Stale", capacity: 600));

        await CreateVenueTests.ShouldBeConflictAsync(response, StaleDetail);
        (await TestData.ReadVenueAsync(Factory.ConnectionString, id)).ShouldBe((700, 2L, "Riverside Hall"));
    }

    [Fact]
    public async Task An_update_that_changes_nothing_still_returns_a_new_version()
    {
        var id = (await Client.CreateVenueAsync())["id"]!.GetValue<Guid>();

        var response = await Client.PutAsJsonAsync($"/api/v1/venues/{id}", VenueUpdateBody(1));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ReadJsonAsync(response))["data"]!["version"]!.GetValue<long>().ShouldBe(2);
    }

    [Fact]
    public async Task Renaming_onto_another_venues_name_returns_409()
    {
        await Client.CreateVenueAsync(name: "Main Hall");
        var id = (await Client.CreateVenueAsync(name: "Side Hall"))["id"]!.GetValue<Guid>();

        var response = await Client.PutAsJsonAsync($"/api/v1/venues/{id}", VenueUpdateBody(1, name: "MAIN hall"));

        await CreateVenueTests.ShouldBeConflictAsync(response, CreateVenueTests.DuplicateDetail);
        (await TestData.ReadVenueAsync(Factory.ConnectionString, id))!.Value.Name.ShouldBe("Side Hall");
    }

    [Fact]
    public async Task Changing_only_the_case_of_its_own_name_is_allowed()
    {
        var id = (await Client.CreateVenueAsync(name: "Main Hall"))["id"]!.GetValue<Guid>();

        var response = await Client.PutAsJsonAsync($"/api/v1/venues/{id}", VenueUpdateBody(1, name: "MAIN HALL"));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ReadJsonAsync(response))["data"]!["name"]!.GetValue<string>().ShouldBe("MAIN HALL");
    }

    [Fact]
    public async Task A_missing_version_returns_400()
    {
        var id = (await Client.CreateVenueAsync())["id"]!.GetValue<Guid>();

        var response = await Client.PutAsJsonAsync($"/api/v1/venues/{id}", VenueUpdateBody(null));

        (await CreateEventTests.ShouldBeValidationProblemAsync(response))["version"].ShouldNotBeNull();
    }

    [Fact]
    public async Task Invalid_fields_return_400_naming_each()
    {
        var id = (await Client.CreateVenueAsync())["id"]!.GetValue<Guid>();

        var response = await Client.PutAsJsonAsync($"/api/v1/venues/{id}", VenueUpdateBody(1, name: "", country: "XX", timeZone: "Mars/Base", capacity: 0));

        var errors = await CreateEventTests.ShouldBeValidationProblemAsync(response);
        foreach (var field in new[] { "name", "country", "timeZone", "capacity" })
        {
            errors[field].ShouldNotBeNull(errors.ToJsonString());
        }
    }

    [Fact]
    public async Task Lowering_the_capacity_below_a_current_events_tickets_returns_400_with_the_count()
    {
        var venueId = await TestData.InsertVenueAsync(Factory.ConnectionString, name: "Riverside Hall", capacity: 500);
        var eventId = await TestData.InsertEventAsync(Factory.ConnectionString, venueId: venueId);
        await TestData.InsertTicketTypeAsync(Factory.ConnectionString, eventId, name: "General admission", quantity: 300);
        await TestData.InsertTicketTypeAsync(Factory.ConnectionString, eventId, name: "VIP", quantity: 100);
        var fitting = await TestData.InsertEventAsync(Factory.ConnectionString, venueId: venueId);
        await TestData.InsertTicketTypeAsync(Factory.ConnectionString, fitting, quantity: 50);

        var response = await Client.PutAsJsonAsync($"/api/v1/venues/{venueId}", VenueUpdateBody(1, capacity: 399));

        var errors = await CreateEventTests.ShouldBeValidationProblemAsync(response);
        errors["capacity"]![0]!.GetValue<string>().ShouldBe("1 event(s) at this venue offer more tickets than the new capacity.");
        (await TestData.ReadVenueAsync(Factory.ConnectionString, venueId)).ShouldBe((500, 1L, "Riverside Hall"));

        var exact = await Client.PutAsJsonAsync($"/api/v1/venues/{venueId}", VenueUpdateBody(1, capacity: 400));
        exact.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task The_error_counts_every_event_over_the_new_capacity()
    {
        var venueId = await TestData.InsertVenueAsync(Factory.ConnectionString, name: "Riverside Hall", capacity: 500);
        foreach (var quantity in new[] { 300, 250 })
        {
            var eventId = await TestData.InsertEventAsync(Factory.ConnectionString, venueId: venueId);
            await TestData.InsertTicketTypeAsync(Factory.ConnectionString, eventId, quantity: quantity);
        }

        var response = await Client.PutAsJsonAsync($"/api/v1/venues/{venueId}", VenueUpdateBody(1, capacity: 200));

        (await CreateEventTests.ShouldBeValidationProblemAsync(response))["capacity"]![0]!.GetValue<string>()
            .ShouldBe("2 event(s) at this venue offer more tickets than the new capacity.");
    }

    [Fact]
    public async Task A_deleted_event_over_the_new_capacity_is_ignored()
    {
        var venueId = await TestData.InsertVenueAsync(Factory.ConnectionString, name: "Riverside Hall", capacity: 500);
        var deleted = await TestData.InsertEventAsync(Factory.ConnectionString, venueId: venueId, isDeleted: true);
        await TestData.InsertTicketTypeAsync(Factory.ConnectionString, deleted, quantity: 450);

        var response = await Client.PutAsJsonAsync($"/api/v1/venues/{venueId}", VenueUpdateBody(1, capacity: 100));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ReadJsonAsync(response))["data"]!["capacity"]!.GetValue<int>().ShouldBe(100);
    }

    [Fact]
    public async Task Raising_the_capacity_is_always_allowed()
    {
        var venueId = await TestData.InsertVenueAsync(Factory.ConnectionString, name: "Riverside Hall", capacity: 100);
        var eventId = await TestData.InsertEventAsync(Factory.ConnectionString, venueId: venueId);

        // Data that already breaks the rule (inserted directly) does not block an increase.
        await TestData.InsertTicketTypeAsync(Factory.ConnectionString, eventId, quantity: 300);

        var response = await Client.PutAsJsonAsync($"/api/v1/venues/{venueId}", VenueUpdateBody(1, capacity: 200));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task An_unknown_or_foreign_venue_returns_404()
    {
        var foreign = await TestData.InsertVenueAsync(Factory.ConnectionString, TestData.OrganizerB, name: "B's hall");

        (await Client.PutAsJsonAsync($"/api/v1/venues/{Guid.CreateVersion7()}", VenueUpdateBody(1))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Client.PutAsJsonAsync($"/api/v1/venues/{foreign}", VenueUpdateBody(1))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await TestData.ReadVenueAsync(Factory.ConnectionString, foreign)).ShouldBe((500, 1L, "B's hall"));
    }
}
