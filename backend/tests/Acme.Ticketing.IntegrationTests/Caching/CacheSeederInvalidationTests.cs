using Acme.Ticketing.Infrastructure.Persistence.Seeding;
using Microsoft.Extensions.DependencyInjection;

namespace Acme.Ticketing.IntegrationTests.Caching;

/// <summary>Research R108: the seeder invalidates what it changes, so a cache that outlived a restart cannot show answers from before the seed.</summary>
public sealed class CacheSeederInvalidationTests : CacheTestBase
{
    [Fact]
    public async Task After_the_seeder_runs_the_next_reads_show_the_seeded_data()
    {
        var emptyEvents = await DataAsync(await GetAsync(Admin, "/api/v1/events?pageSize=50"));
        var emptyVenues = await DataAsync(await GetAsync(Admin, "/api/v1/venues?pageSize=50"));
        await GetAsync(Admin, "/api/v1/events?pageSize=50");
        emptyEvents.AsArray().ShouldBeEmpty();
        emptyVenues.AsArray().ShouldBeEmpty();

        using (var scope = Factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<DevDataSeeder>().SeedAsync(CancellationToken.None);
        }

        (await DataAsync(await GetAsync(Admin, "/api/v1/events?pageSize=50"))).AsArray().Count.ShouldBe(10);
        (await DataAsync(await GetAsync(Admin, "/api/v1/venues?pageSize=50"))).AsArray().Count.ShouldBe(3);
        var eventId = DevDataSeeder.SeedEventIds[0];
        (await GetAsync(Admin, $"/api/v1/events/{eventId}")).IsSuccessStatusCode.ShouldBeTrue();
    }
}
