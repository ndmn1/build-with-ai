using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Caching;

/// <summary>FR-1101, SC-1101 (correctness): a kept answer has the same bytes as the first one, per read a miss then a hit, with one database query.</summary>
public sealed class CacheHitMissTests : CacheTestBase
{
    [Fact]
    public async Task For_each_of_the_six_reads_the_second_answer_has_the_same_bytes_and_comes_from_the_cache()
    {
        var (venueId, eventId, ticketTypeId) = await ArrangeAsync(Admin);

        foreach (var (name, path, table) in SixReads(venueId, eventId, ticketTypeId))
        {
            Meters.Clear();
            Queries.Reset();

            var first = await BodyAsync(await GetAsync(Admin, path));
            var firstQueries = Queries.Count(table);
            var second = await BodyAsync(await GetAsync(Admin, path));

            second.ShouldBe(first, name);
            Queries.Count(table).ShouldBe(firstQueries, $"{name}: the second read must not query {table}");
            Meters.Count("cache.misses").ShouldBe(1, name);
            Meters.Count("cache.hits").ShouldBe(1, name);
        }
    }

    [Fact]
    public async Task The_decimal_scale_of_a_price_and_the_venue_inside_an_event_survive_the_cache()
    {
        var (venueId, eventId, ticketTypeId) = await ArrangeAsync(Admin);

        var ticketType = await BodyAsync(await GetAsync(Admin, $"/api/v1/events/{eventId}/ticket-types/{ticketTypeId}"));
        var hit = await BodyAsync(await GetAsync(Admin, $"/api/v1/events/{eventId}/ticket-types/{ticketTypeId}"));
        var ev = await BodyAsync(await GetAsync(Admin, $"/api/v1/events/{eventId}"));
        var evHit = await BodyAsync(await GetAsync(Admin, $"/api/v1/events/{eventId}"));

        hit.ShouldContain("10.50");
        hit.ShouldBe(ticketType);
        evHit.ShouldContain(venueId.ToString());
        evHit.ShouldBe(ev);
    }

    [Fact]
    public async Task A_different_filter_sort_or_page_is_a_separate_answer()
    {
        await ArrangeAsync(Admin);
        string[] paths = ["/api/v1/events?pageSize=50", "/api/v1/events?pageSize=50&sort=title", "/api/v1/events?pageSize=1&page=1", "/api/v1/events?pageSize=1&page=2", "/api/v1/events?pageSize=50&title=jazz"];

        foreach (var path in paths)
        {
            await GetAsync(Admin, path);
        }

        Meters.Count("cache.misses").ShouldBe(paths.Length);
        Meters.Count("cache.hits").ShouldBe(0);
        foreach (var path in paths)
        {
            await GetAsync(Admin, path);
        }

        Meters.Count("cache.hits").ShouldBe(paths.Length);
    }

    [Fact]
    public async Task A_second_copy_answers_the_next_read_from_the_cache()
    {
        // A copy starts (and seeds, which invalidates) when it is created, so it is created before anything is kept.
        var other = await StartCopyAsync();
        var (_, eventId, _) = await ArrangeAsync(Admin);
        var first = await BodyAsync(await GetAsync(Admin, $"/api/v1/events/{eventId}"));

        other.Queries.Reset();
        var second = await BodyAsync(await GetAsync(other.Admin, $"/api/v1/events/{eventId}"));

        second.ShouldBe(first);
        other.Meters.Count("cache.hits").ShouldBe(1);
        other.Queries.Count("events").ShouldBe(0);
    }
}

/// <summary>FR-1104: an answer is kept for the configured time, then read from the database again.</summary>
public sealed class CacheTtlTests : CacheTestBase
{
    protected override IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?> { ["Cache:TtlSeconds"] = "1" };

    [Fact]
    public async Task After_the_ttl_passes_the_next_read_is_a_miss()
    {
        var (_, eventId, _) = await ArrangeAsync(Admin);
        await GetAsync(Admin, $"/api/v1/events/{eventId}");
        await GetAsync(Admin, $"/api/v1/events/{eventId}");
        Meters.Count("cache.hits").ShouldBe(1);

        await Task.Delay(TimeSpan.FromMilliseconds(1500));
        Meters.Clear();
        await GetAsync(Admin, $"/api/v1/events/{eventId}");

        Meters.Count("cache.misses").ShouldBe(1);
        Meters.Count("cache.hits").ShouldBe(0);
    }
}
