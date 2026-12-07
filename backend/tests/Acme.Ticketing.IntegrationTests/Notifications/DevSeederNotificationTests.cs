using Acme.Ticketing.Infrastructure.Persistence.Seeding;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Acme.Ticketing.IntegrationTests.Messaging;
using Microsoft.Extensions.DependencyInjection;

namespace Acme.Ticketing.IntegrationTests.Notifications;

/// <summary>
/// T074 (DAT-06): the development seeder adds notification settings and one alert preference for the sample organizer, idempotently, and never
/// writes an outbox row, with events off or on (seed rows are not business activity, so no confirmation is sent for a sample order).
/// </summary>
public sealed class DevSeederNotificationTests : IAsyncLifetime
{
    private readonly List<ApiFactory> _factories = [];

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var factory in _factories)
        {
            await factory.DisposeAsync();
        }

        GC.SuppressFinalize(this);
    }

    private async Task<ApiFactory> StartAsync(IReadOnlyDictionary<string, string?> settings)
    {
        var factory = NotificationTestSupport.NewFactory(settings);
        _factories.Add(factory);
        factory.CreateClient().Dispose();
        await factory.ResetDatabaseAsync();
        return factory;
    }

    private static async Task SeedAsync(ApiFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<DevDataSeeder>().SeedAsync(CancellationToken.None);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_seeder_writes_no_outbox_row_and_adds_the_sample_settings_and_alert_once(bool eventsOn)
    {
        var settings = eventsOn ? MessagingTestHelpers.MemorySettings(workers: false) : new Dictionary<string, string?>();
        var factory = await StartAsync(settings);

        await SeedAsync(factory);

        (await MessagingTestHelpers.OutboxAsync(factory.ConnectionString)).ShouldBeEmpty();
        (await OrderTestHelpers.ScalarAsync<long>(factory.ConnectionString, "SELECT count(*) FROM orders")).ShouldBeGreaterThan(0);
        (await OrderTestHelpers.ScalarAsync<long>(factory.ConnectionString, "SELECT count(*) FROM notification_settings")).ShouldBe(1);
        (await OrderTestHelpers.ScalarAsync<long>(factory.ConnectionString, "SELECT count(*) FROM alert_preferences")).ShouldBe(1);
        (await OrderTestHelpers.ScalarAsync<long>(factory.ConnectionString, "SELECT count(*) FROM alert_subscriptions")).ShouldBe(1);

        await SeedAsync(factory);

        (await MessagingTestHelpers.OutboxAsync(factory.ConnectionString)).ShouldBeEmpty();
        (await OrderTestHelpers.ScalarAsync<long>(factory.ConnectionString, "SELECT count(*) FROM notification_settings")).ShouldBe(1);
        (await OrderTestHelpers.ScalarAsync<long>(factory.ConnectionString, "SELECT count(*) FROM alert_preferences")).ShouldBe(1);
    }
}
