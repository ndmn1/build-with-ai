using System.Diagnostics;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Npgsql;

namespace Acme.Ticketing.IntegrationTests.Performance;

/// <summary>
/// SC-005 / SC-107: with 10 000 events stored, p95 of list and get-by-ID stays under 1 s on a developer machine,
/// including token validation, the organizer check and the tenant filter (every request carries the default
/// <c>organizer-admin</c> token of <see cref="IntegrationTestBase.Client"/>).
/// Excluded from CI (shared runners vary); run with <c>dotnet test --filter "Category=Performance"</c>.
/// </summary>
[Trait("Category", "Performance")]
public sealed class EventsPerformanceTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    private const int EventCount = 10_000;
    private const int Requests = 200;
    private static readonly TimeSpan Target = TimeSpan.FromSeconds(1);

    private static readonly string[] ListQueries =
    [
        "/api/v1/events",
        "/api/v1/events?sort=-startsAt",
        "/api/v1/events?sort=title&pageSize=100",
        "/api/v1/events?sort=-createdAt&page=50",
        "/api/v1/events?title=event%2042",
        "/api/v1/events?startsFrom=2030-06-01T00:00:00Z&startsTo=2030-09-01T00:00:00Z&sort=-title",
        "/api/v1/events?page=499&pageSize=20",
    ];

    [Fact]
    public async Task List_and_get_p95_stay_under_one_second_with_10000_events()
    {
        await BulkInsertAsync();
        var ids = await SampleIdsAsync();

        // Warm up connections, JIT and query plans.
        await Client.GetAsync("/api/v1/events");
        await Client.GetAsync($"/api/v1/events/{ids[0]}");

        var listTimes = new List<TimeSpan>(Requests);
        for (var i = 0; i < Requests; i++)
        {
            listTimes.Add(await TimeAsync(ListQueries[i % ListQueries.Length]));
        }

        var getTimes = new List<TimeSpan>(Requests);
        for (var i = 0; i < Requests; i++)
        {
            getTimes.Add(await TimeAsync($"/api/v1/events/{ids[i % ids.Count]}"));
        }

        var listP95 = Percentile95(listTimes);
        var getP95 = Percentile95(getTimes);
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"SC-005/SC-107 with {EventCount} events: list p95 = {listP95.TotalMilliseconds:F1} ms, get p95 = {getP95.TotalMilliseconds:F1} ms");

        listP95.ShouldBeLessThan(Target);
        getP95.ShouldBeLessThan(Target);
    }

    private async Task<TimeSpan> TimeAsync(string url)
    {
        var stopwatch = Stopwatch.StartNew();
        using var response = await Client.GetAsync(url);
        await response.Content.ReadAsByteArrayAsync();
        stopwatch.Stop();
        response.EnsureSuccessStatusCode();
        return stopwatch.Elapsed;
    }

    private static TimeSpan Percentile95(List<TimeSpan> samples)
    {
        var ordered = samples.Order().ToList();
        return ordered[(int)Math.Ceiling(ordered.Count * 0.95) - 1];
    }

    private async Task BulkInsertAsync()
    {
        await using var connection = new NpgsqlConnection(Factory.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO events (id, tenant_id, title, description, starts_at, ends_at, version,
                                created_at, created_by, updated_at, updated_by, is_deleted)
            SELECT gen_random_uuid(), @tenant, 'Event ' || g, 'Generated event ' || g,
                   timestamptz '2030-01-01T00:00:00Z' + (g || ' hours')::interval,
                   timestamptz '2030-01-01T02:00:00Z' + (g || ' hours')::interval,
                   1, now() - (g || ' seconds')::interval, 'perf', now(), 'perf', false
            FROM generate_series(1, @count) AS g
            """,
            connection);
        command.Parameters.AddWithValue("tenant", ApiFactory.DefaultTenantId);
        command.Parameters.AddWithValue("count", EventCount);
        await command.ExecuteNonQueryAsync();
        await using var analyze = new NpgsqlCommand("ANALYZE events", connection);
        await analyze.ExecuteNonQueryAsync();
    }

    private async Task<List<Guid>> SampleIdsAsync()
    {
        await using var connection = new NpgsqlConnection(Factory.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT id FROM events ORDER BY random() LIMIT 200", connection);
        await using var reader = await command.ExecuteReaderAsync();
        var ids = new List<Guid>();
        while (await reader.ReadAsync())
        {
            ids.Add(reader.GetGuid(0));
        }

        return ids;
    }
}
