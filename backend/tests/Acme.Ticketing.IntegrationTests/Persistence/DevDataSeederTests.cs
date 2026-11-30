using Acme.Ticketing.Infrastructure.Persistence.Seeding;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Acme.Ticketing.IntegrationTests.Persistence;

/// <summary>DAT-06, FR-017: deterministic, idempotent sample data, only in Development and Testing.</summary>
public sealed class DevDataSeederTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    [Fact]
    public async Task Seeding_twice_in_testing_leaves_the_same_rows()
    {
        var first = await SeedAsync(Factory);
        var countAfterFirst = await TestData.CountEventsAsync(Factory.ConnectionString);
        var second = await SeedAsync(Factory);

        first.ShouldBe(DevDataSeeder.SeedEventIds.Count);
        second.ShouldBe(0);
        countAfterFirst.ShouldBe(DevDataSeeder.SeedEventIds.Count);
        (await TestData.CountEventsAsync(Factory.ConnectionString)).ShouldBe(DevDataSeeder.SeedEventIds.Count);
        foreach (var id in DevDataSeeder.SeedEventIds)
        {
            var row = await TestData.ReadEventAsync(Factory.ConnectionString, id);
            row.ShouldNotBeNull();
            row.TenantId.ShouldBe(ApiFactory.DefaultTenantId);
        }
    }

    [Fact]
    public async Task Seeding_adds_the_demo_organizers_once_and_keeps_the_events_on_the_default_organizer()
    {
        await SeedAsync(Factory);
        var organizersAfterFirst = await TestData.CountOrganizersAsync(Factory.ConnectionString);
        await SeedAsync(Factory);

        (await TestData.ReadOrganizerAsync(Factory.ConnectionString, DevDataSeeder.DefaultOrganizerId)).ShouldBe(("Default organizer", "Active"));
        (await TestData.ReadOrganizerAsync(Factory.ConnectionString, DevDataSeeder.SecondOrganizerId)).ShouldBe(("Second demo organizer", "Active"));
        (await TestData.ReadOrganizerAsync(Factory.ConnectionString, DevDataSeeder.SuspendedOrganizerId)).ShouldBe(("Suspended demo organizer", "Suspended"));
        DevDataSeeder.SecondOrganizerId.ShouldBe(Guid.Parse("0193f1d2-0000-7000-8000-000000000002"));
        DevDataSeeder.SuspendedOrganizerId.ShouldBe(Guid.Parse("0193f1d2-0000-7000-8000-000000000003"));

        // Organizers A and B from the reset, plus the two demo organizers; the second run adds nothing.
        organizersAfterFirst.ShouldBe(4);
        (await TestData.CountOrganizersAsync(Factory.ConnectionString)).ShouldBe(4);
        foreach (var id in DevDataSeeder.SeedEventIds)
        {
            (await TestData.ReadEventAsync(Factory.ConnectionString, id))!.TenantId.ShouldBe(DevDataSeeder.DefaultOrganizerId);
        }
    }

    [Fact]
    public async Task Seeded_events_are_visible_through_the_api()
    {
        await SeedAsync(Factory);

        var response = await Client.GetAsync($"/api/v1/events/{DevDataSeeder.SeedEventIds[0]}");

        response.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Seeding_does_nothing_in_production()
    {
        await using var production = new ApiFactory(new ApiFactoryOptions { Environment = "Production" });
        production.CreateClient().Dispose();
        await production.ResetDatabaseAsync();

        var inserted = await SeedAsync(production);

        inserted.ShouldBe(0);
        (await TestData.CountEventsAsync(production.ConnectionString)).ShouldBe(0);
        (await TestData.ReadOrganizerAsync(production.ConnectionString, DevDataSeeder.SecondOrganizerId)).ShouldBeNull();
    }

    private static async Task<int> SeedAsync(ApiFactory target)
    {
        await using var scope = target.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<DevDataSeeder>().SeedAsync(CancellationToken.None);
    }
}
