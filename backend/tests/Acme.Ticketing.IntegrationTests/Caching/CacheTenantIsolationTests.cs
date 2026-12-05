using System.Net;
using System.Net.Http.Json;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Caching;

/// <summary>SC-1103, FR-1103, TST-04, SEC-06: two organizers with the same IDs, filters and pages see only their own data, and permission checks come before the cache.</summary>
public sealed class CacheTenantIsolationTests : CacheTestBase
{
    private HttpClient OrganizerB() => Factory.CreateClient(TestTokens.AdminOf(TestData.OrganizerB));

    [Fact]
    public async Task Two_organizers_with_the_same_filters_and_pages_each_get_only_their_own_data()
    {
        var b = OrganizerB();
        var (venueA, eventA, typeA) = await ArrangeAsync(Admin);
        var (venueB, eventB, typeB) = await ArrangeAsync(b);

        foreach (var (_, path, _) in SixReads(venueA, eventA, typeA))
        {
            // warm A's answer first, then B asks for the same URL with its own IDs
            await GetAsync(Admin, path);
            await GetAsync(Admin, path);
        }

        foreach (var (name, path, _) in SixReads(venueB, eventB, typeB))
        {
            var response = await GetAsync(b, path);
            var body = await BodyAsync(response);
            response.StatusCode.ShouldBe(HttpStatusCode.OK, name);
            body.ShouldNotContain(venueA.ToString(), customMessage: name);
            body.ShouldNotContain(eventA.ToString(), customMessage: name);
            body.ShouldNotContain(typeA.ToString(), customMessage: name);
        }

        // the lists hold exactly one item each, and the event list shows B's event only
        var listB = await DataAsync(await GetAsync(b, "/api/v1/events?pageSize=50"));
        listB.AsArray().Select(e => e!["id"]!.GetValue<Guid>()).ShouldBe([eventB]);
        var listA = await DataAsync(await GetAsync(Admin, "/api/v1/events?pageSize=50"));
        listA.AsArray().Select(e => e!["id"]!.GetValue<Guid>()).ShouldBe([eventA]);
    }

    [Fact]
    public async Task A_foreign_id_is_the_same_404_as_without_a_cache_even_when_the_owner_has_it_warm()
    {
        var b = OrganizerB();
        var (venueA, eventA, typeA) = await ArrangeAsync(Admin);
        foreach (var (_, path, _) in SixReads(venueA, eventA, typeA).Where(r => !r.Path.Contains("list", StringComparison.Ordinal) && !r.Path.EndsWith("50", StringComparison.Ordinal)))
        {
            await GetAsync(Admin, path);
            await GetAsync(Admin, path);
        }

        foreach (var path in new[] { $"/api/v1/venues/{venueA}", $"/api/v1/events/{eventA}", $"/api/v1/events/{eventA}/ticket-types/{typeA}", $"/api/v1/events/{eventA}/ticket-types?pageSize=50" })
        {
            (await GetAsync(b, path)).StatusCode.ShouldBe(HttpStatusCode.NotFound, path);
        }
    }

    [Fact]
    public async Task With_a_warm_cache_a_missing_permission_is_still_403_and_nothing_cached_is_returned()
    {
        var (venueId, eventId, typeId) = await ArrangeAsync(Admin);
        using var attendee = Factory.CreateClient(TestTokens.Attendee(1, TestData.OrganizerA));
        var paths = SixReads(venueId, eventId, typeId).Select(r => r.Path).ToList();
        var cold = new List<HttpStatusCode>();
        foreach (var path in paths)
        {
            cold.Add((await GetAsync(attendee, path)).StatusCode);
        }

        foreach (var path in paths)
        {
            await GetAsync(Admin, path);
            await GetAsync(Admin, path);
        }

        for (var i = 0; i < paths.Count; i++)
        {
            var response = await GetAsync(attendee, paths[i]);
            response.StatusCode.ShouldBe(cold[i], paths[i]);
            if (cold[i] != HttpStatusCode.OK)
            {
                (await BodyAsync(response)).ShouldNotContain("Spring Jazz Night");
            }
        }
    }

    [Fact]
    public async Task A_suspended_organizer_is_still_refused_with_a_warm_cache()
    {
        await TestData.InsertSuspendedOrganizerCAsync(Factory.ConnectionString);
        using var suspended = Factory.CreateClient(TestTokens.AdminOf(TestData.OrganizerC));
        var before = (await GetAsync(suspended, "/api/v1/events?pageSize=50")).StatusCode;
        before.ShouldNotBe(HttpStatusCode.OK);

        await GetAsync(Admin, "/api/v1/events?pageSize=50");
        await GetAsync(Admin, "/api/v1/events?pageSize=50");

        (await GetAsync(suspended, "/api/v1/events?pageSize=50")).StatusCode.ShouldBe(before);
    }

    [Fact]
    public async Task An_anonymous_caller_is_refused_with_a_warm_cache()
    {
        var (_, eventId, _) = await ArrangeAsync(Admin);
        await GetAsync(Admin, $"/api/v1/events/{eventId}");
        using var anonymous = Factory.CreateClient();

        (await anonymous.GetAsync($"/api/v1/events/{eventId}")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.PostAsJsonAsync("/api/v1/venues", new { name = "x" })).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}
