using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Events;

/// <summary>US2-1 to US2-6, FR-208–FR-211, FR-217; contracts/events-api-changes.md.</summary>
public sealed class EventVenueTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    private const string VenueNotFound = "Venue not found.";

    private static readonly DateTimeOffset Start = new(2030, 6, 1, 18, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task An_event_created_with_a_venue_shows_it_in_get_and_list()
    {
        var venue = await Client.CreateVenueAsync(name: "Riverside Hall");
        var venueId = venue["id"]!.GetValue<Guid>();

        var response = await Client.PostAsJsonAsync("/api/v1/events", EventBody(venueId));

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var created = (await ReadJsonAsync(response))["data"]!;
        ShouldBeVenue(created, venueId, "Riverside Hall");
        created["version"]!.GetValue<long>().ShouldBe(1);
        var id = created["id"]!.GetValue<Guid>();
        (await TestData.ReadEventVenueIdAsync(Factory.ConnectionString, id)).ShouldBe(venueId);

        ShouldBeVenue((await ReadJsonAsync(await Client.GetAsync($"/api/v1/events/{id}")))["data"]!, venueId, "Riverside Hall");
        var listed = (await ReadJsonAsync(await Client.GetAsync("/api/v1/events")))["data"]!.AsArray().Single()!;
        ShouldBeVenue(listed, venueId, "Riverside Hall");
    }

    [Fact]
    public async Task Update_sets_and_changes_the_venue()
    {
        var first = await TestData.InsertVenueAsync(Factory.ConnectionString, name: "First Hall");
        var second = await TestData.InsertVenueAsync(Factory.ConnectionString, name: "Second Hall");
        var eventId = await TestData.InsertEventAsync(Factory.ConnectionString, startsAt: Start);

        var set = await Client.PutAsJsonAsync($"/api/v1/events/{eventId}", UpdateBody(1, first));
        set.StatusCode.ShouldBe(HttpStatusCode.OK);
        var setData = (await ReadJsonAsync(set))["data"]!;
        ShouldBeVenue(setData, first, "First Hall");
        setData["version"]!.GetValue<long>().ShouldBe(2);

        var moved = await Client.PutAsJsonAsync($"/api/v1/events/{eventId}", UpdateBody(2, second));
        moved.StatusCode.ShouldBe(HttpStatusCode.OK);
        ShouldBeVenue((await ReadJsonAsync(moved))["data"]!, second, "Second Hall");
        (await TestData.ReadEventVenueIdAsync(Factory.ConnectionString, eventId)).ShouldBe(second);
    }

    [Fact]
    public async Task An_update_without_a_venue_removes_it()
    {
        var venueId = await TestData.InsertVenueAsync(Factory.ConnectionString, name: "Riverside Hall");
        var eventId = await TestData.InsertEventAsync(Factory.ConnectionString, startsAt: Start, venueId: venueId);

        var response = await Client.PutAsJsonAsync($"/api/v1/events/{eventId}", new
        {
            title = "Spring Jazz Night",
            startsAt = Start,
            endsAt = Start.AddHours(2),
            version = 1,
        });

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        ShouldHaveNoVenue((await ReadJsonAsync(response))["data"]!);
        (await TestData.ReadEventVenueIdAsync(Factory.ConnectionString, eventId)).ShouldBeNull();
        (await TestData.ReadVenueAsync(Factory.ConnectionString, venueId)).ShouldNotBeNull();
    }

    [Fact]
    public async Task An_unknown_and_a_foreign_venue_get_the_same_400_on_create_and_nothing_is_saved()
    {
        var foreign = await TestData.InsertVenueAsync(Factory.ConnectionString, TestData.OrganizerB, name: "B's hall");

        var unknownResponse = await Client.PostAsJsonAsync("/api/v1/events", EventBody(Guid.CreateVersion7()));
        var foreignResponse = await Client.PostAsJsonAsync("/api/v1/events", EventBody(foreign));

        (await CreateEventTests.ShouldBeValidationProblemAsync(unknownResponse))["venueId"]![0]!.GetValue<string>().ShouldBe(VenueNotFound);
        (await CreateEventTests.ShouldBeValidationProblemAsync(foreignResponse))["venueId"]![0]!.GetValue<string>().ShouldBe(VenueNotFound);
        (await TestData.CountEventsAsync(Factory.ConnectionString)).ShouldBe(0);
    }

    [Fact]
    public async Task An_unknown_and_a_foreign_venue_get_the_same_400_on_update_and_nothing_changes()
    {
        var own = await TestData.InsertVenueAsync(Factory.ConnectionString, name: "Own Hall");
        var foreign = await TestData.InsertVenueAsync(Factory.ConnectionString, TestData.OrganizerB, name: "B's hall");
        var eventId = await TestData.InsertEventAsync(Factory.ConnectionString, startsAt: Start, venueId: own);

        foreach (var venueId in new[] { Guid.CreateVersion7(), foreign })
        {
            var response = await Client.PutAsJsonAsync($"/api/v1/events/{eventId}", UpdateBody(1, venueId, title: "Changed"));

            var errors = await CreateEventTests.ShouldBeValidationProblemAsync(response);
            errors["venueId"]![0]!.GetValue<string>().ShouldBe(VenueNotFound);
            errors.Count.ShouldBe(1);
        }

        var row = await TestData.ReadEventAsync(Factory.ConnectionString, eventId);
        row!.Version.ShouldBe(1);
        row.Title.ShouldBe("Inserted event");
        (await TestData.ReadEventVenueIdAsync(Factory.ConnectionString, eventId)).ShouldBe(own);
    }

    [Fact]
    public async Task A_stale_version_wins_over_an_unknown_venue()
    {
        var eventId = await TestData.InsertEventAsync(Factory.ConnectionString, startsAt: Start);

        var response = await Client.PutAsJsonAsync($"/api/v1/events/{eventId}", UpdateBody(5, Guid.CreateVersion7()));

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task The_list_filters_by_venue_and_an_unknown_venue_gives_an_empty_list()
    {
        var hall = await TestData.InsertVenueAsync(Factory.ConnectionString, name: "Hall");
        var club = await TestData.InsertVenueAsync(Factory.ConnectionString, name: "Club");
        var atHall = await TestData.InsertEventAsync(Factory.ConnectionString, title: "At hall", venueId: hall);
        await TestData.InsertEventAsync(Factory.ConnectionString, title: "At club", venueId: club);
        await TestData.InsertEventAsync(Factory.ConnectionString, title: "Nowhere");
        await TestData.InsertEventAsync(Factory.ConnectionString, title: "Deleted at hall", venueId: hall, isDeleted: true);

        var filtered = await ReadJsonAsync(await Client.GetAsync($"/api/v1/events?venueId={hall}"));
        var data = filtered["data"]!.AsArray();
        data.Select(e => e!["id"]!.GetValue<Guid>()).ShouldBe([atHall]);
        filtered["meta"]!["totalCount"]!.GetValue<int>().ShouldBe(1);

        var unknown = await ReadJsonAsync(await Client.GetAsync($"/api/v1/events?venueId={Guid.CreateVersion7()}"));
        unknown["data"]!.AsArray().ShouldBeEmpty();
        unknown["meta"]!["totalCount"]!.GetValue<int>().ShouldBe(0);
    }

    [Fact]
    public async Task A_malformed_venue_filter_returns_400()
    {
        var response = await Client.GetAsync("/api/v1/events?venueId=not-a-guid");

        (await CreateEventTests.ShouldBeValidationProblemAsync(response))["venueId"].ShouldNotBeNull();
    }

    [Fact]
    public async Task A_foreign_venue_filter_returns_nothing()
    {
        var foreign = await TestData.InsertVenueAsync(Factory.ConnectionString, TestData.OrganizerB, name: "B's hall");
        await TestData.InsertEventAsync(Factory.ConnectionString, TestData.OrganizerB, venueId: foreign);

        var body = await ReadJsonAsync(await Client.GetAsync($"/api/v1/events?venueId={foreign}"));

        body["data"]!.AsArray().ShouldBeEmpty();
    }

    [Fact]
    public async Task Events_without_a_venue_show_venue_null()
    {
        var eventId = await TestData.InsertEventAsync(Factory.ConnectionString);

        ShouldHaveNoVenue((await ReadJsonAsync(await Client.GetAsync($"/api/v1/events/{eventId}")))["data"]!);
        ShouldHaveNoVenue((await ReadJsonAsync(await Client.GetAsync("/api/v1/events")))["data"]!.AsArray().Single()!);
    }

    [Fact]
    public async Task Moving_an_event_to_a_venue_too_small_for_its_tickets_returns_400_and_keeps_the_old_venue()
    {
        var big = await TestData.InsertVenueAsync(Factory.ConnectionString, name: "Big Hall", capacity: 1000);
        var small = await TestData.InsertVenueAsync(Factory.ConnectionString, name: "Small Hall", capacity: 500);
        var eventId = await TestData.InsertEventAsync(Factory.ConnectionString, startsAt: Start, venueId: big);
        await TestData.InsertTicketTypeAsync(Factory.ConnectionString, eventId, name: "General admission", quantity: 600);
        await TestData.InsertTicketTypeAsync(Factory.ConnectionString, eventId, name: "VIP", quantity: 200);

        var response = await Client.PutAsJsonAsync($"/api/v1/events/{eventId}", UpdateBody(1, small));

        (await CreateEventTests.ShouldBeValidationProblemAsync(response))["venueId"]![0]!.GetValue<string>()
            .ShouldBe("The event offers 800 tickets but the venue holds 500.");
        (await TestData.ReadEventVenueIdAsync(Factory.ConnectionString, eventId)).ShouldBe(big);
        (await TestData.ReadEventAsync(Factory.ConnectionString, eventId))!.Version.ShouldBe(1);
    }

    [Fact]
    public async Task A_venue_that_holds_exactly_the_tickets_offered_is_accepted()
    {
        var venueId = await TestData.InsertVenueAsync(Factory.ConnectionString, name: "Exact Hall", capacity: 800);
        var eventId = await TestData.InsertEventAsync(Factory.ConnectionString, startsAt: Start);
        await TestData.InsertTicketTypeAsync(Factory.ConnectionString, eventId, quantity: 800);

        var response = await Client.PutAsJsonAsync($"/api/v1/events/{eventId}", UpdateBody(1, venueId));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task An_end_before_a_ticket_types_sales_end_returns_400()
    {
        var eventId = await TestData.InsertEventAsync(Factory.ConnectionString, startsAt: Start, endsAt: Start.AddHours(3));
        await TestData.InsertTicketTypeAsync(Factory.ConnectionString, eventId, name: "Early bird", salesEndsAt: Start.AddHours(2));

        var response = await Client.PutAsJsonAsync($"/api/v1/events/{eventId}", UpdateBody(1, null, endsAt: Start.AddHours(1)));

        (await CreateEventTests.ShouldBeValidationProblemAsync(response))["endsAt"]![0]!.GetValue<string>()
            .ShouldBe("End can't be before the sales end of ticket type 'Early bird'.");

        var atSalesEnd = await Client.PutAsJsonAsync($"/api/v1/events/{eventId}", UpdateBody(1, null, endsAt: Start.AddHours(2)));
        atSalesEnd.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task An_end_at_or_before_a_start_only_sales_start_returns_400()
    {
        var eventId = await TestData.InsertEventAsync(Factory.ConnectionString, startsAt: Start, endsAt: Start.AddHours(3));
        await TestData.InsertTicketTypeAsync(Factory.ConnectionString, eventId, name: "Early bird", salesStartsAt: Start.AddHours(2));

        var response = await Client.PutAsJsonAsync($"/api/v1/events/{eventId}", UpdateBody(1, null, endsAt: Start.AddHours(2)));

        (await CreateEventTests.ShouldBeValidationProblemAsync(response))["endsAt"]![0]!.GetValue<string>()
            .ShouldBe("End must be after the sales start of ticket type 'Early bird'.");
    }

    [Fact]
    public async Task Updating_an_event_leaves_its_ticket_types_untouched()
    {
        // Plan "Why the event version stays put" / research R39: EventRepository.Update marks only the root as
        // modified, so an event update must not bump, restamp or audit the ticket types it loaded.
        var first = await TestData.InsertVenueAsync(Factory.ConnectionString, name: "First Hall", capacity: 1000);
        var second = await TestData.InsertVenueAsync(Factory.ConnectionString, name: "Second Hall", capacity: 1000);
        var eventId = await TestData.InsertEventAsync(Factory.ConnectionString, startsAt: Start, venueId: first);
        var seeded = Start.AddYears(-5);
        var general = await TestData.InsertTicketTypeAsync(Factory.ConnectionString, eventId, name: "General admission", quantity: 300, createdAt: seeded);
        var vip = await TestData.InsertTicketTypeAsync(Factory.ConnectionString, eventId, name: "VIP", quantity: 50, createdAt: seeded);
        var before = new[]
        {
            await TestData.ReadTicketTypeStampAsync(Factory.ConnectionString, general),
            await TestData.ReadTicketTypeStampAsync(Factory.ConnectionString, vip),
        };

        var retitled = await Client.PutAsJsonAsync($"/api/v1/events/{eventId}", UpdateBody(1, first, title: "Retitled"));
        retitled.StatusCode.ShouldBe(HttpStatusCode.OK);
        var moved = await Client.PutAsJsonAsync($"/api/v1/events/{eventId}", UpdateBody(2, second, title: "Retitled"));
        moved.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ReadJsonAsync(moved))["data"]!["version"]!.GetValue<long>().ShouldBe(3);

        var after = new[]
        {
            await TestData.ReadTicketTypeStampAsync(Factory.ConnectionString, general),
            await TestData.ReadTicketTypeStampAsync(Factory.ConnectionString, vip),
        };
        after.ShouldBe(before);
        after.ShouldAllBe(s => s!.Value.Version == 1 && s.Value.UpdatedBy == "seed");
        (await TestData.ReadAuditRecordsAsync(Factory.ConnectionString, general)).ShouldBeEmpty();
        (await TestData.ReadAuditRecordsAsync(Factory.ConnectionString, vip)).ShouldBeEmpty();
        (await TestData.ReadAuditRecordsAsync(Factory.ConnectionString, eventId)).Select(r => r.Action)
            .ShouldBe(["event.updated", "event.updated"]);
    }

    private static object EventBody(Guid? venueId) => new
    {
        title = "Spring Jazz Night",
        startsAt = Start,
        endsAt = Start.AddHours(3),
        venueId,
    };

    private static object UpdateBody(long version, Guid? venueId, string title = "Inserted event", DateTimeOffset? endsAt = null) => new
    {
        title,
        startsAt = Start,
        endsAt = endsAt ?? Start.AddHours(2),
        venueId,
        version,
    };

    private static void ShouldBeVenue(JsonNode eventData, Guid venueId, string name)
    {
        var venue = eventData["venue"]!.AsObject();
        venue.Select(p => p.Key).ShouldBe(["id", "name"], ignoreOrder: true);
        venue["id"]!.GetValue<Guid>().ShouldBe(venueId);
        venue["name"]!.GetValue<string>().ShouldBe(name);
    }

    private static void ShouldHaveNoVenue(JsonNode eventData)
    {
        eventData.AsObject().ContainsKey("venue").ShouldBeTrue();
        eventData["venue"].ShouldBeNull();
    }
}
