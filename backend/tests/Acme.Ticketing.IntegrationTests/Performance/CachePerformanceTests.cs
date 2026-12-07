using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Acme.Ticketing.IntegrationTests.Caching;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Npgsql;
using Xunit.Sdk;

namespace Acme.Ticketing.IntegrationTests.Performance;

/// <summary>
/// SC-1101(b) (research R102, R111): the p95 of event and venue reads is at least 10 % lower with the cache on than off (the 40 % figure is a goal for a networked database, not asserted locally), for 2 000 sequential
/// reads and for 20 concurrent clients. The ticket type figure is lower because the live counts are always read, so it is reported and not
/// asserted. Excluded from CI; run with <c>dotnet test --filter "Category=Performance"</c>.
/// </summary>
[Trait("Category", "Performance")]
public sealed class CachePerformanceTests : CacheTestBase
{
    private const int Reads = 2_000;
    private const int Clients = 20;
    private const double RequiredGain = 0.10;

    public override ValueTask DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        return base.DisposeAsync();
    }

    [Fact]
    public async Task Event_and_venue_reads_are_at_least_ten_percent_faster_at_p95_with_the_cache_on()
    {
        var off = await StartCopyAsync(new Dictionary<string, string?> { ["Cache:Enabled"] = "false" });
        var (venueId, eventId, ticketTypeId) = await ArrangeAsync(Admin);
        for (var i = 0; i < 40; i++)
        {
            await CreateTicketTypeAsync(Admin, eventId, $"Type {i}", quantity: 5);
        }

        var cases = new[]
        {
            (Name: "event", Path: $"/api/v1/events/{eventId}", Asserted: true),
            (Name: "venue", Path: $"/api/v1/venues/{venueId}", Asserted: true),
            (Name: "event list", Path: "/api/v1/events?pageSize=50", Asserted: true),
            (Name: "venue list", Path: "/api/v1/venues?pageSize=50", Asserted: true),
            (Name: "ticket type", Path: $"/api/v1/events/{eventId}/ticket-types/{ticketTypeId}", Asserted: false),
            (Name: "ticket type list", Path: $"/api/v1/events/{eventId}/ticket-types?pageSize=50", Asserted: false),
        };
        var report = new List<string>();
        var failures = new List<string>();
        foreach (var (name, path, asserted) in cases)
        {
            await WarmUpAsync(off.Admin, path);
            await WarmUpAsync(Admin, path);
            foreach (var mode in new[] { "sequential", "concurrent" })
            {
                var without = await MeasureAsync(off.Admin, path, mode);
                var with = await MeasureAsync(Admin, path, mode);
                var gain = 1 - (with.TotalMilliseconds / without.TotalMilliseconds);
                report.Add($"{name} {mode}: p95 off {without.TotalMilliseconds:F1} ms, on {with.TotalMilliseconds:F1} ms, gain {gain:P0}");
                if (asserted && gain < RequiredGain)
                {
                    failures.Add(report[^1]);
                }
            }
        }

        Console.WriteLine(string.Join(Environment.NewLine, report));
        if (failures.Count > 0)
        {
            throw new XunitException("Less than 10 % gain:" + Environment.NewLine + string.Join(Environment.NewLine, failures) + Environment.NewLine + string.Join(Environment.NewLine, report));
        }
    }

    private static async Task WarmUpAsync(HttpClient client, string path)
    {
        for (var i = 0; i < 50; i++)
        {
            (await client.GetAsync(path)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }
    }

    private static async Task<TimeSpan> MeasureAsync(HttpClient client, string path, string mode)
    {
        var times = new ConcurrentBag<TimeSpan>();
        if (mode == "sequential")
        {
            for (var i = 0; i < Reads; i++)
            {
                times.Add(await TimeOneAsync(client, path));
            }
        }
        else
        {
            var remaining = Reads;
            await Task.WhenAll(Enumerable.Range(0, Clients).Select(_ => Task.Run(async () =>
            {
                while (Interlocked.Decrement(ref remaining) >= 0)
                {
                    times.Add(await TimeOneAsync(client, path));
                }
            })));
        }

        var sorted = times.Order().ToList();
        return sorted[(int)Math.Ceiling(sorted.Count * 0.95) - 1];
    }

    private static async Task<TimeSpan> TimeOneAsync(HttpClient client, string path)
    {
        var start = Stopwatch.GetTimestamp();
        using var response = await client.GetAsync(path);
        await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return Stopwatch.GetElapsedTime(start);
    }
}
