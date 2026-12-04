using System.Diagnostics;
using Acme.Ticketing.Application.Jobs;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Acme.Ticketing.IntegrationTests.Jobs;
using static Acme.Ticketing.IntegrationTests.Infrastructure.OrderTestHelpers;

namespace Acme.Ticketing.IntegrationTests.Performance;

/// <summary>
/// SC-406: with 100 000 expired idempotency records and 10 000 expired orders waiting, the p95 of a read request stays within
/// 10 % of its baseline while the jobs clear the backlog. Local only, like SC-005; run with
/// <c>dotnet test --filter "Category=Performance"</c>.
/// </summary>
[Trait("Category", "Performance")]
public sealed class JobsPerformanceTests : JobTestBase
{
    private const int Requests = 200;

    [Fact]
    public async Task Request_p95_stays_within_ten_percent_of_the_baseline_while_the_jobs_clear_a_backlog()
    {
        var (eventId, typeId) = await ArrangeEventAsync(quantity: 100_000);
        using var admin = Factory.CreateClient(TestTokens.DefaultAdmin());
        await admin.GetAsync($"/api/v1/events/{eventId}/ticket-types", TestContext.Current.CancellationToken);
        var baseline = await MeasureP95Async(admin, eventId);

        await ExecuteAsync(
            ConnectionString,
            $"""
            INSERT INTO idempotency_records (id, tenant_id, caller_id, key, fingerprint, state, lease_expires_at, expires_at,
                                             version, created_at, created_by, updated_at, updated_by)
            SELECT gen_random_uuid(), '{TestData.OrganizerA}', 'attendee-1', 'perf-' || n, '\x01', 'completed',
                   now() - interval '2 days', now() - interval '1 day' - n * interval '1 second', 1, now(), 'test', now(), 'test'
            FROM generate_series(1, 100000) n
            """);
        await Parallel.ForEachAsync(
            Enumerable.Range(0, 10_000),
            new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = TestContext.Current.CancellationToken },
            async (n, _) => await InsertAwaitingAsync(eventId, typeId, 60 + n % 5000, quantity: 1));

        var work = Task.Run(
            async () =>
            {
                await RunExpiryAsync(batchSize: 5000);
                await RunPurgeAsync(batchSize: 100_000);
            },
            TestContext.Current.CancellationToken);
        var underLoad = await MeasureP95Async(admin, eventId);
        await work;

        TestContext.Current.TestOutputHelper?.WriteLine(
            $"SC-406: baseline p95 = {baseline.TotalMilliseconds:F1} ms, under backlog p95 = {underLoad.TotalMilliseconds:F1} ms");
        underLoad.ShouldBeLessThanOrEqualTo(baseline * 1.1 + TimeSpan.FromMilliseconds(5));
    }

    private static async Task<TimeSpan> MeasureP95Async(HttpClient client, Guid eventId)
    {
        var samples = new List<TimeSpan>(Requests);
        for (var i = 0; i < Requests; i++)
        {
            var watch = Stopwatch.StartNew();
            using var response = await client.GetAsync($"/api/v1/events/{eventId}/ticket-types", TestContext.Current.CancellationToken);
            await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
            watch.Stop();
            response.EnsureSuccessStatusCode();
            samples.Add(watch.Elapsed);
        }

        var ordered = samples.Order().ToList();
        return ordered[(int)Math.Ceiling(ordered.Count * 0.95) - 1];
    }
}
