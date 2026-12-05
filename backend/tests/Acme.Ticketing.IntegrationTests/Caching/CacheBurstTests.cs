namespace Acme.Ticketing.IntegrationTests.Caching;

/// <summary>SC-1106, research R100, R111: 100 simultaneous reads of one unkept answer cause at most 2 database reads on one copy.</summary>
public sealed class CacheBurstTests : CacheTestBase
{
    [Fact]
    public async Task One_hundred_simultaneous_reads_of_one_unkept_event_query_the_database_at_most_twice()
    {
        var (_, eventId, _) = await ArrangeAsync(Admin);
        await Admin.GetAsync($"/api/v1/events/{Guid.NewGuid()}"); // warms the connections
        Queries.Slow = ("FROM events", TimeSpan.FromMilliseconds(400));
        Queries.Reset();

        var reads = Enumerable.Range(0, 100).Select(_ => Task.Run(() => Admin.GetAsync($"/api/v1/events/{eventId}"))).ToList();
        var responses = await Task.WhenAll(reads);

        responses.ShouldAllBe(r => r.IsSuccessStatusCode);
        Queries.Count("events").ShouldBeLessThanOrEqualTo(2);
        Queries.Count("events").ShouldBeGreaterThanOrEqualTo(1);
    }

    [Fact]
    public async Task One_hundred_simultaneous_reads_of_one_unkept_list_query_the_database_at_most_twice()
    {
        await ArrangeAsync(Admin);
        Queries.Slow = ("FROM venues", TimeSpan.FromMilliseconds(400));
        Queries.Reset();

        var reads = Enumerable.Range(0, 100).Select(_ => Task.Run(() => Admin.GetAsync("/api/v1/venues?pageSize=50"))).ToList();
        var responses = await Task.WhenAll(reads);

        responses.ShouldAllBe(r => r.IsSuccessStatusCode);
        Queries.Count("venues").ShouldBeLessThanOrEqualTo(4); // the list query counts the page and the total
    }
}
