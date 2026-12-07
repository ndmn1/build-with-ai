using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Caching;

/// <summary>INT-04 verify step, SC-1102, FR-1106: after any acknowledged write every read on every copy shows the new state.</summary>
public sealed class CacheInvalidationTests : CacheTestBase
{
    private CacheCopy _other = null!;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        _other = await StartCopyAsync();
    }

    [Fact]
    public async Task A_venue_that_is_created_updated_and_deleted_is_seen_at_once_on_both_copies()
    {
        var venue = await Admin.CreateVenueAsync("Riverside Hall");
        var id = venue["id"]!.GetValue<Guid>();
        await WarmAsync($"/api/v1/venues/{id}", "/api/v1/venues?pageSize=50");
        (await ListIdsAsync("/api/v1/venues?pageSize=50")).ShouldBe([id]);

        var second = await Admin.CreateVenueAsync("Blue Note Club", city: "Amsterdam");
        (await ListIdsAsync("/api/v1/venues?pageSize=50")).Count.ShouldBe(2);
        (await TotalAsync("/api/v1/venues?pageSize=50")).ShouldBe(2);

        var updated = await DataAsync(await Admin.PutAsJsonAsync($"/api/v1/venues/{id}", VenueTestHelpers.VenueUpdateBody(venue["version"]!.GetValue<long>(), name: "Riverside Hall 2")));
        foreach (var client in Both)
        {
            var node = await DataAsync(await client.GetAsync($"/api/v1/venues/{id}"));
            node["name"]!.GetValue<string>().ShouldBe("Riverside Hall 2");
            node["version"]!.GetValue<long>().ShouldBe(updated["version"]!.GetValue<long>());
        }

        (await Admin.PutAsJsonAsync($"/api/v1/venues/{id}", VenueTestHelpers.VenueUpdateBody(venue["version"]!.GetValue<long>(), name: "Stale"))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await DataAsync(await Admin.GetAsync($"/api/v1/venues/{id}")))["name"]!.GetValue<string>().ShouldBe("Riverside Hall 2");

        (await Admin.DeleteAsync($"/api/v1/venues/{id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        foreach (var client in Both)
        {
            (await client.GetAsync($"/api/v1/venues/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await ListIdsAsync("/api/v1/venues?pageSize=50", client)).ShouldBe([second["id"]!.GetValue<Guid>()]);
        }
    }

    [Fact]
    public async Task An_event_that_is_created_updated_and_deleted_is_seen_at_once_on_both_copies()
    {
        var first = await CreateEventAsync(Admin, "Spring Jazz Night");
        var id = first["id"]!.GetValue<Guid>();
        await WarmAsync($"/api/v1/events/{id}", "/api/v1/events?pageSize=50");

        var second = await CreateEventAsync(Admin, "Indie Rock Showcase");
        foreach (var client in Both)
        {
            (await ListIdsAsync("/api/v1/events?pageSize=50", client)).Count.ShouldBe(2);
            (await TotalAsync("/api/v1/events?pageSize=50", client)).ShouldBe(2);
        }

        var start = DateTimeOffset.UtcNow.AddDays(40);
        var updated = await DataAsync(await Admin.PutAsJsonAsync($"/api/v1/events/{id}", new { title = "Renamed", description = (string?)null, startsAt = start, endsAt = start.AddHours(2), version = first["version"]!.GetValue<long>(), venueId = (Guid?)null }));
        foreach (var client in Both)
        {
            var node = await DataAsync(await client.GetAsync($"/api/v1/events/{id}"));
            node["title"]!.GetValue<string>().ShouldBe("Renamed");
            node["version"]!.GetValue<long>().ShouldBe(updated["version"]!.GetValue<long>());
            (await TitlesAsync("/api/v1/events?pageSize=50", client)).ShouldContain("Renamed");
        }

        (await Admin.PutAsJsonAsync($"/api/v1/events/{id}", new { title = "Stale", description = (string?)null, startsAt = start, endsAt = start.AddHours(2), version = first["version"]!.GetValue<long>(), venueId = (Guid?)null })).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        (await Admin.DeleteAsync($"/api/v1/events/{id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        foreach (var client in Both)
        {
            (await client.GetAsync($"/api/v1/events/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await ListIdsAsync("/api/v1/events?pageSize=50", client)).ShouldBe([second["id"]!.GetValue<Guid>()]);
        }
    }

    [Fact]
    public async Task A_venue_rename_shows_in_the_event_and_a_venue_in_use_cannot_be_deleted()
    {
        var venue = await Admin.CreateVenueAsync("Riverside Hall");
        var venueId = venue["id"]!.GetValue<Guid>();
        var ev = await CreateEventAsync(Admin, venueId: venueId);
        var eventId = ev["id"]!.GetValue<Guid>();
        await WarmAsync($"/api/v1/events/{eventId}", "/api/v1/events?pageSize=50");

        await DataAsync(await Admin.PutAsJsonAsync($"/api/v1/venues/{venueId}", VenueTestHelpers.VenueUpdateBody(venue["version"]!.GetValue<long>(), name: "Renamed Hall")));

        foreach (var client in Both)
        {
            (await DataAsync(await client.GetAsync($"/api/v1/events/{eventId}")))["venue"]!["name"]!.GetValue<string>().ShouldBe("Renamed Hall");
            (await DataAsync(await client.GetAsync("/api/v1/events?pageSize=50"))).AsArray().Single()!["venue"]!["name"]!.GetValue<string>().ShouldBe("Renamed Hall");
        }

        await WarmAsync($"/api/v1/venues/{venueId}", "/api/v1/venues?pageSize=50");
        (await Admin.DeleteAsync($"/api/v1/venues/{venueId}")).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        foreach (var client in Both)
        {
            (await client.GetAsync($"/api/v1/venues/{venueId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await client.GetAsync($"/api/v1/events/{eventId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        (await Admin.DeleteAsync($"/api/v1/events/{eventId}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Admin.DeleteAsync($"/api/v1/venues/{venueId}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        foreach (var client in Both)
        {
            (await client.GetAsync($"/api/v1/venues/{venueId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await ListIdsAsync("/api/v1/venues?pageSize=50", client)).ShouldBeEmpty();
        }
    }

    [Fact]
    public async Task Ticket_type_create_price_change_and_delete_show_in_the_item_the_list_and_tickets_offered()
    {
        var eventId = (await CreateEventAsync(Admin))["id"]!.GetValue<Guid>();
        var first = await CreateTicketTypeAsync(Admin, eventId, "General", 10.50m, 100);
        var firstId = first["id"]!.GetValue<Guid>();
        var list = $"/api/v1/events/{eventId}/ticket-types?pageSize=50";
        await WarmAsync($"/api/v1/events/{eventId}/ticket-types/{firstId}", list);
        (await OfferedAsync(list)).ShouldBe(100);

        var second = await CreateTicketTypeAsync(Admin, eventId, "VIP", 60m, 30);
        foreach (var client in Both)
        {
            (await OfferedAsync(list, client)).ShouldBe(130);
            (await ListIdsAsync(list, client)).Count.ShouldBe(2);
        }

        var response = await Admin.PutAsJsonAsync($"/api/v1/events/{eventId}/ticket-types/{firstId}", new { name = "General", description = (string?)null, price = 12.25m, currency = "EUR", quantity = 80, salesStartsAt = (DateTimeOffset?)null, salesEndsAt = (DateTimeOffset?)null, version = first["version"]!.GetValue<long>() });
        var updated = await DataAsync(response);
        foreach (var client in Both)
        {
            var item = await DataAsync(await client.GetAsync($"/api/v1/events/{eventId}/ticket-types/{firstId}"));
            item["price"]!.GetValue<decimal>().ShouldBe(12.25m);
            item["version"]!.GetValue<long>().ShouldBe(updated["version"]!.GetValue<long>());
            (await OfferedAsync(list, client)).ShouldBe(110);
        }

        (await Admin.DeleteAsync($"/api/v1/events/{eventId}/ticket-types/{second["id"]!.GetValue<Guid>()}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        foreach (var client in Both)
        {
            (await client.GetAsync($"/api/v1/events/{eventId}/ticket-types/{second["id"]!.GetValue<Guid>()}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await OfferedAsync(list, client)).ShouldBe(80);
            (await ListIdsAsync(list, client)).ShouldBe([firstId]);
        }
    }

    [Fact]
    public async Task Deleting_an_event_makes_its_ticket_types_not_found()
    {
        var eventId = (await CreateEventAsync(Admin))["id"]!.GetValue<Guid>();
        var typeId = (await CreateTicketTypeAsync(Admin, eventId))["id"]!.GetValue<Guid>();
        var list = $"/api/v1/events/{eventId}/ticket-types?pageSize=50";
        await WarmAsync($"/api/v1/events/{eventId}/ticket-types/{typeId}", list);

        (await Admin.DeleteAsync($"/api/v1/events/{eventId}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        foreach (var client in Both)
        {
            (await client.GetAsync($"/api/v1/events/{eventId}/ticket-types/{typeId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await client.GetAsync(list)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }
    }

    [Fact]
    public async Task A_refused_write_leaves_the_kept_answer_unchanged()
    {
        var venue = await Admin.CreateVenueAsync("Riverside Hall");
        var id = venue["id"]!.GetValue<Guid>();
        var before = await BodyAsync(await Admin.GetAsync($"/api/v1/venues/{id}"));
        await Admin.GetAsync($"/api/v1/venues/{id}");

        (await Admin.PutAsJsonAsync($"/api/v1/venues/{id}", VenueTestHelpers.VenueUpdateBody(venue["version"]!.GetValue<long>() + 5, name: "Nope"))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Admin.PostAsJsonAsync("/api/v1/venues", VenueTestHelpers.VenueBody(name: "Riverside Hall"))).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        foreach (var client in Both)
        {
            (await BodyAsync(await client.GetAsync($"/api/v1/venues/{id}"))).ShouldBe(before);
        }
    }

    private IEnumerable<HttpClient> Both => [Admin, _other.Admin];

    private async Task WarmAsync(params string[] paths)
    {
        foreach (var client in Both)
        {
            foreach (var path in paths)
            {
                await client.GetAsync(path);
                await client.GetAsync(path);
            }
        }
    }

    private async Task<List<Guid>> ListIdsAsync(string path, HttpClient? client = null) =>
        [.. (await DataAsync(await (client ?? Admin).GetAsync(path))).AsArray().Select(n => n!["id"]!.GetValue<Guid>())];

    private async Task<List<string>> TitlesAsync(string path, HttpClient client) =>
        [.. (await DataAsync(await client.GetAsync(path))).AsArray().Select(n => n!["title"]!.GetValue<string>())];

    private async Task<int> TotalAsync(string path, HttpClient? client = null) =>
        JsonNode.Parse(await BodyAsync(await (client ?? Admin).GetAsync(path)))!["meta"]!["totalCount"]!.GetValue<int>();

    private async Task<long> OfferedAsync(string path, HttpClient? client = null) =>
        JsonNode.Parse(await BodyAsync(await (client ?? Admin).GetAsync(path)))!["meta"]!["ticketsOffered"]!.GetValue<long>();
}
