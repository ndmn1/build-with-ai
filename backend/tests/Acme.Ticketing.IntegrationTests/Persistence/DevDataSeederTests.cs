using Acme.Ticketing.Infrastructure.Persistence.Seeding;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using static Acme.Ticketing.IntegrationTests.Infrastructure.VenueTestHelpers;

namespace Acme.Ticketing.IntegrationTests.Persistence;

/// <summary>DAT-06, FR-017, FR-226: deterministic, idempotent sample data, only in Development and Testing.</summary>
public sealed class DevDataSeederTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    [Fact]
    public async Task Seeding_twice_in_testing_leaves_the_same_rows()
    {
        var first = await SeedAsync(Factory);
        var countAfterFirst = await TestData.CountEventsAsync(Factory.ConnectionString);
        var second = await SeedAsync(Factory);

        first.ShouldBe(DevDataSeeder.SeedEventIds.Count);
        second.ShouldBe(0);
        countAfterFirst.ShouldBe(DevDataSeeder.SeedEventIds.Count);
        (await TestData.CountEventsAsync(Factory.ConnectionString)).ShouldBe(DevDataSeeder.SeedEventIds.Count);
        foreach (var id in DevDataSeeder.SeedEventIds)
        {
            var row = await TestData.ReadEventAsync(Factory.ConnectionString, id);
            row.ShouldNotBeNull();
            row.TenantId.ShouldBe(ApiFactory.DefaultTenantId);
        }
    }

    [Fact]
    public async Task Seeding_adds_the_demo_organizers_once_and_keeps_the_events_on_the_default_organizer()
    {
        await SeedAsync(Factory);
        var organizersAfterFirst = await TestData.CountOrganizersAsync(Factory.ConnectionString);
        await SeedAsync(Factory);

        (await TestData.ReadOrganizerAsync(Factory.ConnectionString, DevDataSeeder.DefaultOrganizerId)).ShouldBe(("Default organizer", "Active"));
        (await TestData.ReadOrganizerAsync(Factory.ConnectionString, DevDataSeeder.SecondOrganizerId)).ShouldBe(("Second demo organizer", "Active"));
        (await TestData.ReadOrganizerAsync(Factory.ConnectionString, DevDataSeeder.SuspendedOrganizerId)).ShouldBe(("Suspended demo organizer", "Suspended"));
        DevDataSeeder.SecondOrganizerId.ShouldBe(Guid.Parse("0193f1d2-0000-7000-8000-000000000002"));
        DevDataSeeder.SuspendedOrganizerId.ShouldBe(Guid.Parse("0193f1d2-0000-7000-8000-000000000003"));

        // Organizers A and B from the reset, plus the two demo organizers; the second run adds nothing.
        organizersAfterFirst.ShouldBe(4);
        (await TestData.CountOrganizersAsync(Factory.ConnectionString)).ShouldBe(4);
        foreach (var id in DevDataSeeder.SeedEventIds)
        {
            (await TestData.ReadEventAsync(Factory.ConnectionString, id))!.TenantId.ShouldBe(DevDataSeeder.DefaultOrganizerId);
        }
    }

    /// <summary>Feature 004 (T113, FR-329): sample orders in each stored status, idempotent by request key.</summary>
    [Fact]
    public async Task Seeding_adds_sample_orders_in_every_status_with_tickets_and_a_second_run_adds_nothing()
    {
        await SeedAsync(Factory);
        var statuses = await OrderTestHelpers.ScalarAsync<string>(
            Factory.ConnectionString, "SELECT string_agg(DISTINCT status, ',' ORDER BY status) FROM orders");
        var orders = await OrderTestHelpers.ScalarAsync<long>(Factory.ConnectionString, "SELECT count(*) FROM orders");
        var tickets = await OrderTestHelpers.ScalarAsync<long>(Factory.ConnectionString, "SELECT count(*) FROM tickets");
        var voidTickets = await OrderTestHelpers.ScalarAsync<long>(Factory.ConnectionString, "SELECT count(*) FROM tickets WHERE status = 'void'");
        var charges = await OrderTestHelpers.ScalarAsync<long>(Factory.ConnectionString, "SELECT count(*) FROM payments WHERE kind = 'charge' AND outcome = 'succeeded'");

        await SeedAsync(Factory);

        statuses.ShouldBe("awaiting_payment,cancelled,expired,paid,refunded");
        orders.ShouldBeGreaterThan(0);
        tickets.ShouldBeGreaterThan(0);
        voidTickets.ShouldBeGreaterThan(0);
        charges.ShouldBeGreaterThan(0);
        (await OrderTestHelpers.ScalarAsync<long>(Factory.ConnectionString, "SELECT count(*) FROM orders")).ShouldBe(orders);
        (await OrderTestHelpers.ScalarAsync<long>(Factory.ConnectionString, "SELECT count(*) FROM tickets")).ShouldBe(tickets);
        (await OrderTestHelpers.ScalarAsync<long>(Factory.ConnectionString, "SELECT count(DISTINCT attendee_id) FROM orders")).ShouldBe(2);
    }

    [Fact]
    public async Task Seeding_adds_up_to_two_sample_check_ins_per_event_by_the_sample_door_staff_and_a_second_run_adds_nothing()
    {
        await SeedAsync(Factory);
        var rows = await QueryAsync(
            Factory.ConnectionString,
            "SELECT event_id, gate, staff_id, staff_name FROM check_ins ORDER BY event_id, gate",
            r => (EventId: r.GetGuid(0), Gate: r.GetString(1), StaffId: r.GetString(2), StaffName: r.GetString(3)));
        var audits = await OrderTestHelpers.ScalarAsync<long>(Factory.ConnectionString, "SELECT count(*) FROM audit_records WHERE item_type = 'check-in'");
        var notYet = await OrderTestHelpers.ScalarAsync<long>(
            Factory.ConnectionString,
            "SELECT count(*) FROM tickets t WHERE t.status = 'valid' AND NOT EXISTS (SELECT 1 FROM check_ins c WHERE c.ticket_id = t.id)");

        await SeedAsync(Factory);

        rows.ShouldNotBeEmpty();
        rows.ShouldAllBe(r => r.StaffId == "dora" && r.StaffName == "Dora Door" && (r.Gate == "North door" || r.Gate == "South door"));
        rows.GroupBy(r => r.EventId).ShouldAllBe(g => g.Count() <= 2);
        audits.ShouldBe(rows.Count);
        notYet.ShouldBeGreaterThan(0);
        (await OrderTestHelpers.ScalarAsync<long>(Factory.ConnectionString, "SELECT count(*) FROM check_ins")).ShouldBe(rows.Count);
        (await OrderTestHelpers.ScalarAsync<long>(Factory.ConnectionString, "SELECT count(*) FROM audit_records WHERE item_type = 'check-in'")).ShouldBe(audits);
    }
    [Fact]
    public async Task Seeded_events_are_visible_through_the_api()
    {
        await SeedAsync(Factory);

        var response = await Client.GetAsync($"/api/v1/events/{DevDataSeeder.SeedEventIds[0]}");

        response.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Seeding_does_nothing_in_production()
    {
        await using var production = new ApiFactory(new ApiFactoryOptions { Environment = "Production" });
        production.CreateClient().Dispose();
        await production.ResetDatabaseAsync();

        var inserted = await SeedAsync(production);

        inserted.ShouldBe(0);
        (await TestData.CountEventsAsync(production.ConnectionString)).ShouldBe(0);
        (await TestData.ReadOrganizerAsync(production.ConnectionString, DevDataSeeder.SecondOrganizerId)).ShouldBeNull();
        (await TestData.CountRowsAsync(production.ConnectionString, "venues")).ShouldBe(0);
        (await TestData.CountRowsAsync(production.ConnectionString, "ticket_types")).ShouldBe(0);
        (await TestData.CountRowsAsync(production.ConnectionString, "check_ins")).ShouldBe(0);
    }

    [Fact]
    public async Task Seeding_adds_the_four_sample_venues_for_their_organizers()
    {
        await SeedAsync(Factory);

        var venues = await QueryAsync(
            Factory.ConnectionString,
            "SELECT id, tenant_id, name, city, country, time_zone, capacity FROM venues ORDER BY name",
            r => (Id: r.GetGuid(0), Tenant: r.GetGuid(1), Name: r.GetString(2), City: r.GetString(3), Country: r.GetString(4), TimeZone: r.GetString(5), Capacity: r.GetInt32(6)));

        venues.ShouldBe(
        [
            (DevDataSeeder.BlueNoteClubId, DevDataSeeder.DefaultOrganizerId, "Blue Note Club", "Amsterdam", "NL", "Europe/Amsterdam", 150),
            (DevDataSeeder.CityParkGroundsId, DevDataSeeder.DefaultOrganizerId, "City Park Grounds", "Berlin", "DE", "Europe/Berlin", 5000),
            (DevDataSeeder.HarbourPavilionId, DevDataSeeder.SecondOrganizerId, "Harbour Pavilion", "Hamburg", "DE", "Europe/Berlin", 400),
            (DevDataSeeder.RiversideHallId, DevDataSeeder.DefaultOrganizerId, "Riverside Hall", "Berlin", "DE", "Europe/Berlin", 800),
        ]);
        DevDataSeeder.SeedVenueIds.ShouldBe(venues.Select(v => v.Id), ignoreOrder: true);
    }

    [Fact]
    public async Task Every_sample_event_gets_a_default_organizer_venue_and_two_or_three_eur_ticket_types_within_capacity()
    {
        await SeedAsync(Factory);

        var defaultVenues = new[] { DevDataSeeder.RiversideHallId, DevDataSeeder.BlueNoteClubId, DevDataSeeder.CityParkGroundsId };
        var perEvent = await QueryAsync(
            Factory.ConnectionString,
            """
            SELECT e.id, e.venue_id, v.capacity, count(t.id), count(DISTINCT t.currency), min(t.currency), coalesce(sum(t.quantity), 0)::bigint,
                   bool_and(t.tenant_id = e.tenant_id)
            FROM events e
            JOIN venues v ON v.id = e.venue_id
            LEFT JOIN ticket_types t ON t.event_id = e.id
            GROUP BY e.id, e.venue_id, v.capacity
            """,
            r => (EventId: r.GetGuid(0), VenueId: r.GetGuid(1), Capacity: r.GetInt32(2), TicketTypes: r.GetInt64(3), Currencies: r.GetInt64(4),
                  Currency: r.GetString(5), Offered: r.GetInt64(6), SameTenant: r.GetBoolean(7)));

        perEvent.Select(e => e.EventId).ShouldBe(DevDataSeeder.SeedEventIds, ignoreOrder: true);
        foreach (var row in perEvent)
        {
            defaultVenues.ShouldContain(row.VenueId);
            row.TicketTypes.ShouldBeInRange(2, 3);
            row.Currencies.ShouldBe(1);
            row.Currency.ShouldBe("EUR");
            row.Offered.ShouldBeLessThanOrEqualTo(row.Capacity);
            row.SameTenant.ShouldBeTrue();
        }

        var ticketTypeIds = await QueryAsync(Factory.ConnectionString, "SELECT id FROM ticket_types", r => r.GetGuid(0));
        ticketTypeIds.ShouldBe(DevDataSeeder.SeedTicketTypeIds.Select(t => t.TicketTypeId), ignoreOrder: true);
    }

    [Fact]
    public async Task Seeded_ticket_types_are_visible_through_the_api_cheapest_first()
    {
        await SeedAsync(Factory);

        var body = await ReadJsonAsync(await Client.GetAsync($"/api/v1/events/{DevDataSeeder.SeedEventIds[0]}/ticket-types"));

        var prices = body["data"]!.AsArray().Select(t => t!["price"]!.GetValue<decimal>()).ToList();
        prices.Count.ShouldBeInRange(2, 3);
        prices.ShouldBeInOrder();
        body["meta"]!["ticketsOffered"]!.GetValue<long>().ShouldBe(await TestData.ReadTicketsOfferedAsync(Factory.ConnectionString, DevDataSeeder.SeedEventIds[0]));
    }

    [Fact]
    public async Task A_second_run_adds_nothing()
    {
        await SeedAsync(Factory);
        var venues = await TestData.CountRowsAsync(Factory.ConnectionString, "venues");
        var ticketTypes = await TestData.CountRowsAsync(Factory.ConnectionString, "ticket_types");
        var auditRecords = await TestData.CountAuditRecordsAsync(Factory.ConnectionString);
        var eventVersions = await EventVersionsAsync();

        (await SeedAsync(Factory)).ShouldBe(0);

        (await TestData.CountRowsAsync(Factory.ConnectionString, "venues")).ShouldBe(venues);
        (await TestData.CountRowsAsync(Factory.ConnectionString, "ticket_types")).ShouldBe(ticketTypes);
        (await TestData.CountAuditRecordsAsync(Factory.ConnectionString)).ShouldBe(auditRecords);
        (await EventVersionsAsync()).ShouldBe(eventVersions);
    }

    [Fact]
    public async Task A_sample_event_that_already_has_a_venue_keeps_it()
    {
        var custom = await TestData.InsertVenueAsync(Factory.ConnectionString, DevDataSeeder.DefaultOrganizerId, name: "Custom Hall", capacity: 10_000);
        var sampleId = DevDataSeeder.SeedEventIds[0];
        await TestData.InsertEventAsync(Factory.ConnectionString, DevDataSeeder.DefaultOrganizerId, title: "Spring Jazz Night", id: sampleId, venueId: custom);

        await SeedAsync(Factory);

        (await TestData.ReadEventVenueIdAsync(Factory.ConnectionString, sampleId)).ShouldBe(custom);
        (await TestData.ReadEventAsync(Factory.ConnectionString, sampleId))!.Title.ShouldBe("Spring Jazz Night");
    }

    [Fact]
    public async Task An_ended_sample_event_gets_a_venue_but_no_ticket_types_and_seeding_does_not_fail()
    {
        var ended = DevDataSeeder.SeedEventIds[1];
        var start = DateTimeOffset.UtcNow.AddDays(-5);
        await TestData.InsertEventAsync(Factory.ConnectionString, DevDataSeeder.DefaultOrganizerId, title: "Indie Rock Showcase", startsAt: start, id: ended, endsAt: start.AddHours(4));

        var inserted = await SeedAsync(Factory);

        inserted.ShouldBe(DevDataSeeder.SeedEventIds.Count - 1);
        (await TestData.ReadEventVenueIdAsync(Factory.ConnectionString, ended)).ShouldBe(DevDataSeeder.RiversideHallId);
        (await TestData.ReadTicketsOfferedAsync(Factory.ConnectionString, ended)).ShouldBe(0);
        (await TestData.ReadTicketsOfferedAsync(Factory.ConnectionString, DevDataSeeder.SeedEventIds[0])).ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task A_sample_venue_whose_name_the_organizer_already_uses_in_any_case_is_skipped()
    {
        // Names are unique per organizer, ignoring case: an existing "riverside HALL" counts as the sample.
        var own = await TestData.InsertVenueAsync(Factory.ConnectionString, DevDataSeeder.DefaultOrganizerId, name: "riverside HALL", capacity: 10_000);

        // The default organizer's own "Harbour Pavilion" does not block the second organizer's sample of that name.
        await TestData.InsertVenueAsync(Factory.ConnectionString, DevDataSeeder.DefaultOrganizerId, name: "Harbour Pavilion");

        await SeedAsync(Factory);

        (await TestData.ReadVenueAsync(Factory.ConnectionString, DevDataSeeder.RiversideHallId)).ShouldBeNull();
        (await TestData.ReadVenueAsync(Factory.ConnectionString, own)).ShouldBe((10_000, 1L, "riverside HALL"));
        (await TestData.ReadVenueAsync(Factory.ConnectionString, DevDataSeeder.HarbourPavilionId)).ShouldNotBeNull();

        // Sample event 2 belongs at Riverside Hall, which was not seeded: it gets no venue, but still its ticket types.
        var atRiverside = DevDataSeeder.SeedEventIds[1];
        (await TestData.ReadEventVenueIdAsync(Factory.ConnectionString, atRiverside)).ShouldBeNull();
        (await TestData.ReadTicketsOfferedAsync(Factory.ConnectionString, atRiverside)).ShouldBe(700);
        (await TestData.ReadEventVenueIdAsync(Factory.ConnectionString, DevDataSeeder.SeedEventIds[0])).ShouldBe(DevDataSeeder.BlueNoteClubId);
        (await SeedAsync(Factory)).ShouldBe(0);
    }

    [Fact]
    public async Task A_sample_event_offering_more_tickets_than_its_sample_venue_holds_gets_no_venue()
    {
        // Sample event 1 belongs at Blue Note Club (150); this one already offers 500.
        var sampleId = DevDataSeeder.SeedEventIds[0];
        await TestData.InsertEventAsync(Factory.ConnectionString, DevDataSeeder.DefaultOrganizerId, title: "Spring Jazz Night", startsAt: DateTimeOffset.UtcNow.AddDays(14), id: sampleId);
        await TestData.InsertTicketTypeAsync(Factory.ConnectionString, sampleId, DevDataSeeder.DefaultOrganizerId, name: "Balcony", quantity: 500);

        await SeedAsync(Factory);

        (await TestData.ReadEventVenueIdAsync(Factory.ConnectionString, sampleId)).ShouldBeNull();
        (await TestData.ReadEventAsync(Factory.ConnectionString, sampleId))!.Version.ShouldBe(1);

        // Without a venue there is no capacity limit, so the sample ticket types (100 + 30) are still added.
        (await TestData.ReadTicketsOfferedAsync(Factory.ConnectionString, sampleId)).ShouldBe(630);
    }

    [Fact]
    public async Task A_sample_ticket_type_that_no_longer_fits_a_changed_sample_event_is_skipped_and_seeding_does_not_fail()
    {
        // Sample event 1 now sells in USD: the EUR samples break the one-currency rule (DomainValidationException).
        var inUsd = DevDataSeeder.SeedEventIds[0];
        await TestData.InsertEventAsync(Factory.ConnectionString, DevDataSeeder.DefaultOrganizerId, title: "Spring Jazz Night", startsAt: DateTimeOffset.UtcNow.AddDays(14), id: inUsd);
        var usd = await TestData.InsertTicketTypeAsync(Factory.ConnectionString, inUsd, DevDataSeeder.DefaultOrganizerId, name: "Standing", price: 20.00m, currency: "USD", quantity: 10);

        // Sample event 3 already has a "vip" ticket type: the sample "VIP" clashes by name (DomainConflictException).
        var withVip = DevDataSeeder.SeedEventIds[2];
        await TestData.InsertEventAsync(Factory.ConnectionString, DevDataSeeder.DefaultOrganizerId, title: "Chamber Music Matinee", startsAt: DateTimeOffset.UtcNow.AddDays(28), id: withVip);
        var vip = await TestData.InsertTicketTypeAsync(Factory.ConnectionString, withVip, DevDataSeeder.DefaultOrganizerId, name: "vip", quantity: 5);

        var inserted = await SeedAsync(Factory);

        inserted.ShouldBe(DevDataSeeder.SeedEventIds.Count - 2);
        var inUsdTicketTypes = await TicketTypeIdsAsync(inUsd);
        inUsdTicketTypes.ShouldBe([usd]);
        (await TestData.ReadEventVenueIdAsync(Factory.ConnectionString, inUsd)).ShouldBe(DevDataSeeder.BlueNoteClubId);

        var withVipTicketTypes = await TicketTypeIdsAsync(withVip);
        withVipTicketTypes.ShouldBe([vip, DevDataSeeder.SeedTicketTypeId(withVip, 0)], ignoreOrder: true);
        (await TestData.ReadTicketTypeAsync(Factory.ConnectionString, vip))!.Value.Quantity.ShouldBe(5);

        // The other sample events are seeded as usual, and a second run still adds nothing.
        (await TestData.ReadTicketsOfferedAsync(Factory.ConnectionString, DevDataSeeder.SeedEventIds[1])).ShouldBe(700);
        (await SeedAsync(Factory)).ShouldBe(0);
        (await TicketTypeIdsAsync(withVip)).Count.ShouldBe(2);
    }

    private async Task<List<Guid>> TicketTypeIdsAsync(Guid eventId) =>
        await QueryAsync(Factory.ConnectionString, "SELECT id FROM ticket_types WHERE event_id = @id ORDER BY id", r => r.GetGuid(0), ("id", eventId));

    private async Task<List<(Guid Id, long Version, Guid? VenueId)>> EventVersionsAsync() =>
        await QueryAsync(
            Factory.ConnectionString,
            "SELECT id, version, venue_id FROM events ORDER BY id",
            r => (r.GetGuid(0), r.GetInt64(1), r.IsDBNull(2) ? (Guid?)null : r.GetGuid(2)));

    private static async Task<int> SeedAsync(ApiFactory target)
    {
        await using var scope = target.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<DevDataSeeder>().SeedAsync(CancellationToken.None);
    }
}
