using System.Net;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Venues;

/// <summary>US1-5, US1-6; contracts/venues-api.md Delete; FR-207, research R44, R45.</summary>
public sealed class DeleteVenueTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    [Fact]
    public async Task Delete_returns_204_and_the_venue_is_gone()
    {
        var id = (await Client.CreateVenueAsync())["id"]!.GetValue<Guid>();

        var response = await Client.DeleteAsync($"/api/v1/venues/{id}");

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await response.Content.ReadAsStringAsync()).ShouldBeEmpty();
        (await Client.GetAsync($"/api/v1/venues/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await TestData.ReadVenueAsync(Factory.ConnectionString, id)).ShouldBeNull();
    }

    [Fact]
    public async Task Deleting_again_returns_404()
    {
        var id = (await Client.CreateVenueAsync())["id"]!.GetValue<Guid>();
        (await Client.DeleteAsync($"/api/v1/venues/{id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await Client.DeleteAsync($"/api/v1/venues/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_venue_used_by_current_events_returns_409_with_the_count_and_is_kept()
    {
        var venueId = await TestData.InsertVenueAsync(Factory.ConnectionString, name: "Busy Hall");
        await TestData.InsertEventAsync(Factory.ConnectionString, venueId: venueId);
        await TestData.InsertEventAsync(Factory.ConnectionString, venueId: venueId);
        await TestData.InsertEventAsync(Factory.ConnectionString, venueId: venueId, isDeleted: true);

        var response = await Client.DeleteAsync($"/api/v1/venues/{venueId}");

        await CreateVenueTests.ShouldBeConflictAsync(response, "The venue is used by 2 current event(s) and can't be deleted.");
        (await TestData.ReadVenueAsync(Factory.ConnectionString, venueId)).ShouldNotBeNull();
    }

    [Fact]
    public async Task A_venue_used_only_by_a_deleted_event_is_deleted_and_that_event_loses_its_venue()
    {
        var venueId = await TestData.InsertVenueAsync(Factory.ConnectionString, name: "Old Hall");
        var deletedEvent = await TestData.InsertEventAsync(Factory.ConnectionString, venueId: venueId, isDeleted: true);

        var response = await Client.DeleteAsync($"/api/v1/venues/{venueId}");

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await TestData.ReadVenueAsync(Factory.ConnectionString, venueId)).ShouldBeNull();
        (await TestData.ReadEventVenueIdAsync(Factory.ConnectionString, deletedEvent)).ShouldBeNull();
        (await TestData.ReadEventAsync(Factory.ConnectionString, deletedEvent))!.IsDeleted.ShouldBeTrue();
    }

    [Fact]
    public async Task An_unknown_malformed_or_foreign_venue_returns_404()
    {
        var foreign = await TestData.InsertVenueAsync(Factory.ConnectionString, TestData.OrganizerB, name: "B's hall");

        (await Client.DeleteAsync($"/api/v1/venues/{Guid.CreateVersion7()}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Client.DeleteAsync("/api/v1/venues/not-a-guid")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Client.DeleteAsync($"/api/v1/venues/{foreign}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await TestData.ReadVenueAsync(Factory.ConnectionString, foreign)).ShouldNotBeNull();
    }
}
