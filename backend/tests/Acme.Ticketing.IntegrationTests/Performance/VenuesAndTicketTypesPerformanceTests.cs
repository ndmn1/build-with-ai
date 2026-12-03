using System.Diagnostics;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Npgsql;

namespace Acme.Ticketing.IntegrationTests.Performance;

/// <summary>
/// SC-206 (research R50): with 1 000 venues and 10 000 ticket types (200 events × 50) stored for one organizer, p95 of
/// venue list and get and ticket type list and get stays under 1 s on a developer machine, including token validation,
/// the organizer check and the tenant filter. Excluded from CI (shared runners vary); run with
/// <c>dotnet test --filter "Category=Performance"</c>.
/// </summary>
[Trait("Category", "Performance")]
public sealed class VenuesAndTicketTypesPerformanceTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    private const int VenueCount = 1_000;
    private const int EventCount = 200;
    private const int TicketTypesPerEvent = 50;
    private const int Requests = 200;
    private static readonly TimeSpan Target = TimeSpan.FromSeconds(1);

    private static readonly string[] VenueListQueries =
    [
        "/api/v1/venues",
        "/api/v1/venues?sort=-name",
        "/api/v1/venues?sort=city&pageSize=100",
        "/api/v1/venues?sort=-createdAt&page=25",
        "/api/v1/venues?name=venue%2042",
        "/api/v1/venues?city=hamburg&country=de",
        "/api/v1/venues?page=49&pageSize=20",
    ];

    private static readonly string[] TicketTypeListQueries =
    [
        string.Empty,
        "?sort=-price",
        "?sort=name&pageSize=100",
        "?sort=salesStartsAt",
        "?sort=-createdAt&page=2&pageSize=20",
    ];

    [Fact]
    public async Task Venue_and_ticket_type_list_and_get_p95_stay_under_one_second()
    {
        await BulkInsertAsync();
        var venueIds = await SampleAsync("SELECT id, id FROM venues ORDER BY random() LIMIT 200");
        var ticketTypes = await SampleAsync("SELECT event_id, id FROM ticket_types ORDER BY random() LIMIT 200");

        // Warm up connections, JIT and query plans.
        await Client.GetAsync("/api/v1/venues");
        await Client.GetAsync($"/api/v1/venues/{venueIds[0].Item}");
        await Client.GetAsync($"/api/v1/events/{ticketTypes[0].Parent}/ticket-types");
        await Client.GetAsync($"/api/v1/events/{ticketTypes[0].Parent}/ticket-types/{ticketTypes[0].Item}");

        var venueList = await TimeAllAsync(i => VenueListQueries[i % VenueListQueries.Length]);
        var venueGet = await TimeAllAsync(i => $"/api/v1/venues/{venueIds[i % venueIds.Count].Item}");
        var ticketTypeList = await TimeAllAsync(i =>
            $"/api/v1/events/{ticketTypes[i % ticketTypes.Count].Parent}/ticket-types{TicketTypeListQueries[i % TicketTypeListQueries.Length]}");
        var ticketTypeGet = await TimeAllAsync(i =>
            $"/api/v1/events/{ticketTypes[i % ticketTypes.Count].Parent}/ticket-types/{ticketTypes[i % ticketTypes.Count].Item}");

        TestContext.Current.TestOutputHelper?.WriteLine(
            $"SC-206 with {VenueCount} venues and {EventCount * TicketTypesPerEvent} ticket types: " +
            $"venue list p95 = {venueList.TotalMilliseconds:F1} ms, venue get p95 = {venueGet.TotalMilliseconds:F1} ms, " +
            $"ticket type list p95 = {ticketTypeList.TotalMilliseconds:F1} ms, ticket type get p95 = {ticketTypeGet.TotalMilliseconds:F1} ms");

        venueList.ShouldBeLessThan(Target);
        venueGet.ShouldBeLessThan(Target);
        ticketTypeList.ShouldBeLessThan(Target);
        ticketTypeGet.ShouldBeLessThan(Target);
    }

    private async Task<TimeSpan> TimeAllAsync(Func<int, string> url)
    {
        var times = new List<TimeSpan>(Requests);
        for (var i = 0; i < Requests; i++)
        {
            var stopwatch = Stopwatch.StartNew();
            using var response = await Client.GetAsync(url(i));
            await response.Content.ReadAsByteArrayAsync();
            stopwatch.Stop();
            response.EnsureSuccessStatusCode();
            times.Add(stopwatch.Elapsed);
        }

        var ordered = times.Order().ToList();
        return ordered[(int)Math.Ceiling(ordered.Count * 0.95) - 1];
    }

    private async Task BulkInsertAsync()
    {
        await using var connection = new NpgsqlConnection(Factory.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO venues (id, tenant_id, name, address_line1, city, country, time_zone, capacity,
                                version, created_at, created_by, updated_at, updated_by)
            SELECT gen_random_uuid(), @tenant, 'Venue ' || g, 'Street ' || g,
                   (ARRAY['Berlin', 'Hamburg', 'Munich', 'Amsterdam'])[1 + g % 4],
                   (ARRAY['DE', 'DE', 'DE', 'NL'])[1 + g % 4], 'Europe/Berlin', 100000,
                   1, now() - (g || ' seconds')::interval, 'perf', now(), 'perf'
            FROM generate_series(1, @venues) AS g;

            INSERT INTO events (id, tenant_id, title, description, starts_at, ends_at, version,
                                created_at, created_by, updated_at, updated_by, is_deleted)
            SELECT gen_random_uuid(), @tenant, 'Event ' || g, NULL,
                   timestamptz '2030-01-01T00:00:00Z' + (g || ' days')::interval,
                   timestamptz '2030-01-01T04:00:00Z' + (g || ' days')::interval,
                   1, now(), 'perf', now(), 'perf', false
            FROM generate_series(1, @events) AS g;

            INSERT INTO ticket_types (id, tenant_id, event_id, name, price, currency, quantity, sales_starts_at,
                                      version, created_at, created_by, updated_at, updated_by)
            SELECT gen_random_uuid(), @tenant, e.id, 'Type ' || t, (t + 0.00)::numeric, 'EUR', 10,
                   CASE WHEN t % 3 = 0 THEN NULL ELSE timestamptz '2029-01-01T00:00:00Z' + (t || ' hours')::interval END,
                   1, now() - (t || ' seconds')::interval, 'perf', now(), 'perf'
            FROM events e CROSS JOIN generate_series(1, @perEvent) AS t;

            ANALYZE venues;
            ANALYZE events;
            ANALYZE ticket_types;
            """,
            connection);
        command.Parameters.AddWithValue("tenant", ApiFactory.DefaultTenantId);
        command.Parameters.AddWithValue("venues", VenueCount);
        command.Parameters.AddWithValue("events", EventCount);
        command.Parameters.AddWithValue("perEvent", TicketTypesPerEvent);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<List<(Guid Parent, Guid Item)>> SampleAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(Factory.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<(Guid, Guid)>();
        while (await reader.ReadAsync())
        {
            rows.Add((reader.GetGuid(0), reader.GetGuid(1)));
        }

        return rows;
    }
}
