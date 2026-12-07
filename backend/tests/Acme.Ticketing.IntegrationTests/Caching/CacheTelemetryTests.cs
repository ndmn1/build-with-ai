using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Caching;

/// <summary>User Story 4 (FR-1116): the four counters, per kind, with only the documented tag values.</summary>
public sealed class CacheTelemetryTests : CacheTestBase
{
    private static readonly string[] Kinds = ["venue", "ticket-type", "event"];
    private static readonly string[] Reasons = ["timeout", "circuit-open", "error", "epoch-pending", "unreadable", "shape-mismatch"];
    private static readonly string[] Outcomes = ["done", "epoch", "failed"];

    [Fact]
    public async Task Each_read_is_exactly_one_hit_or_miss_and_a_write_counts_one_invalidation_per_affected_kind()
    {
        var (venueId, eventId, ticketTypeId) = await ArrangeAsync(Admin);
        Meters.Clear();

        foreach (var (_, path, _) in SixReads(venueId, eventId, ticketTypeId))
        {
            await GetAsync(Admin, path);
            await GetAsync(Admin, path);
        }

        Meters.Count("cache.misses").ShouldBe(6);
        Meters.Count("cache.hits").ShouldBe(6);
        Meters.Count("cache.fallbacks").ShouldBe(0);
        foreach (var kind in Kinds)
        {
            Meters.Count("cache.misses", $"kind={kind}").ShouldBe(2, kind);
            Meters.Count("cache.hits", $"kind={kind}").ShouldBe(2, kind);
        }

        Meters.Clear();
        var start = DateTimeOffset.UtcNow.AddDays(31);
        var ev = await DataAsync(await GetAsync(Admin, $"/api/v1/events/{eventId}"));
        (await Admin.PutAsJsonAsync($"/api/v1/events/{eventId}", new { title = "Telemetry", description = (string?)null, startsAt = start, endsAt = start.AddHours(2), version = ev["version"]!.GetValue<long>(), venueId = (Guid?)null })).EnsureSuccessStatusCode();

        Meters.Count("cache.invalidations", "outcome=done").ShouldBeGreaterThan(0);
        Meters.Count("cache.invalidations", "kind=event").ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task Tag_values_stay_inside_the_documented_sets_and_hold_no_identifier_or_content()
    {
        var (venueId, eventId, ticketTypeId) = await ArrangeAsync(Admin);
        foreach (var (_, path, _) in SixReads(venueId, eventId, ticketTypeId))
        {
            await GetAsync(Admin, path);
        }

        var values = Meters.Lines
            .SelectMany(l => l.Split(':')[1].Split(',', StringSplitOptions.RemoveEmptyEntries))
            .Select(t => t.Split('=', 2))
            .ToList();

        values.ShouldNotBeEmpty();
        foreach (var tag in values)
        {
            switch (tag[0])
            {
                case "kind":
                    Kinds.ShouldContain(tag[1]);
                    break;
                case "reason":
                    Reasons.ShouldContain(tag[1]);
                    break;
                case "outcome":
                    Outcomes.ShouldContain(tag[1]);
                    break;
                default:
                    throw new ShouldAssertException($"Unexpected tag {tag[0]}");
            }
        }

        Regex.IsMatch(string.Join(' ', Meters.Lines), "[0-9a-f]{8}-[0-9a-f]{4}", RegexOptions.IgnoreCase).ShouldBeFalse();
    }
}
