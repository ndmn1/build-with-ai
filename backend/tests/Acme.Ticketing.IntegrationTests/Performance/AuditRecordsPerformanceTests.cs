using System.Diagnostics;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Npgsql;

namespace Acme.Ticketing.IntegrationTests.Performance;

/// <summary>
/// SC-110: with 10 000 audit records stored, p95 of the audit list, unfiltered and filtered, stays under 1 s on a
/// developer machine. Excluded from CI like SC-005; run with <c>dotnet test --filter "Category=Performance"</c>.
/// </summary>
[Trait("Category", "Performance")]
public sealed class AuditRecordsPerformanceTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    private const int RecordCount = 10_000;
    private const int Requests = 200;
    private static readonly TimeSpan Target = TimeSpan.FromSeconds(1);

    [Fact]
    public async Task List_p95_stays_under_one_second_with_10000_records()
    {
        var item = await BulkInsertAsync();
        string[] queries =
        [
            "/api/v1/audit-records",
            "/api/v1/audit-records?pageSize=100",
            "/api/v1/audit-records?page=250&pageSize=20",
            $"/api/v1/audit-records?itemType=event&itemId={item}",
            "/api/v1/audit-records?actorId=actor-7",
            "/api/v1/audit-records?action=event.deleted",
            "/api/v1/audit-records?occurredFrom=2026-06-01T00:00:00Z&occurredTo=2026-06-08T00:00:00Z",
        ];

        // Warm up connections, JIT and query plans.
        await Client.GetAsync(queries[0]);

        var unfiltered = new List<TimeSpan>(Requests);
        var filtered = new List<TimeSpan>(Requests);
        for (var i = 0; i < Requests; i++)
        {
            unfiltered.Add(await TimeAsync(queries[i % 3]));
            filtered.Add(await TimeAsync(queries[3 + (i % 4)]));
        }

        var unfilteredP95 = Percentile95(unfiltered);
        var filteredP95 = Percentile95(filtered);
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"SC-110 with {RecordCount} audit records: unfiltered p95 = {unfilteredP95.TotalMilliseconds:F1} ms, filtered p95 = {filteredP95.TotalMilliseconds:F1} ms");

        unfilteredP95.ShouldBeLessThan(Target);
        filteredP95.ShouldBeLessThan(Target);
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

    /// <summary>10 000 records over one year, 20 actors, three actions, items with five records each. Returns one item ID.</summary>
    private async Task<Guid> BulkInsertAsync()
    {
        await using var connection = new NpgsqlConnection(Factory.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO audit_records (id, tenant_id, occurred_at, actor_id, actor_name, action, item_type, item_id, outcome,
                                       correlation_id, changes, version, created_at, created_by, updated_at, updated_by)
            SELECT gen_random_uuid(), @tenant,
                   timestamptz '2026-01-01T00:00:00Z' + (g || ' minutes')::interval * 52,
                   'actor-' || (g % 20), 'Actor ' || (g % 20),
                   (ARRAY['event.created', 'event.updated', 'event.deleted'])[1 + g % 3],
                   'event', md5('item-' || (g / 5))::uuid, 'Succeeded', 'perf-' || g,
                   '[{"field":"title","oldValue":"Old","newValue":"New"}]'::jsonb,
                   1, now(), 'perf', now(), 'perf'
            FROM generate_series(1, @count) AS g
            """,
            connection);
        command.Parameters.AddWithValue("tenant", ApiFactory.DefaultTenantId);
        command.Parameters.AddWithValue("count", RecordCount);
        await command.ExecuteNonQueryAsync();
        await using var analyze = new NpgsqlCommand("ANALYZE audit_records", connection);
        await analyze.ExecuteNonQueryAsync();
        await using var item = new NpgsqlCommand("SELECT md5('item-100')::uuid", connection);
        return (Guid)(await item.ExecuteScalarAsync())!;
    }
}
