using System.Net;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Venues;

/// <summary>US1-1, US1-8; contracts/venues-api.md Get.</summary>
public sealed class GetVenueTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    [Fact]
    public async Task Get_returns_every_field_of_the_venue()
    {
        var created = await Client.CreateVenueAsync();
        var id = created["id"]!.GetValue<Guid>();

        var response = await Client.GetAsync($"/api/v1/venues/{id}");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = await ReadJsonAsync(response);
        body["meta"]!.AsObject().Count.ShouldBe(0);
        var data = body["data"]!.AsObject();
        data.Select(p => p.Key).ShouldBe(
            ["id", "name", "addressLine1", "addressLine2", "city", "region", "postalCode", "country", "timeZone", "capacity",
             "version", "createdAt", "createdBy", "updatedAt", "updatedBy"],
            ignoreOrder: true);
        data.ToJsonString().ShouldBe(created.ToJsonString());
    }

    [Fact]
    public async Task An_unknown_id_returns_404()
    {
        var response = await Client.GetAsync($"/api/v1/venues/{Guid.CreateVersion7()}");

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
    }

    [Fact]
    public async Task A_malformed_id_returns_404()
    {
        (await Client.GetAsync("/api/v1/venues/not-a-guid")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Another_organizers_venue_returns_404()
    {
        var foreign = await TestData.InsertVenueAsync(Factory.ConnectionString, TestData.OrganizerB, name: "B's hall");

        (await Client.GetAsync($"/api/v1/venues/{foreign}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
