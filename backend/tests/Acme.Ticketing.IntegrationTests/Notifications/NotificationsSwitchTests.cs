using System.Collections.Concurrent;
using System.Net;
using Acme.Ticketing.Application.Jobs;
using Acme.Ticketing.Application.Notifications;
using Acme.Ticketing.Infrastructure.Notifications;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Acme.Ticketing.IntegrationTests.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.IntegrationTests.Notifications;

/// <summary>
/// T064 (FR-1230 to FR-1232, FR-1237): notifications off means no dispatcher work, no readiness entry, no counters and no template read; on
/// without events stops the start naming both keys; on with the provider unreachable starts and serves as before; an API-only copy sends nothing
/// and says so in one log line. Each test has its own host and no shared fixture (a second host on the database would dispatch the rows too).
/// </summary>
public sealed class NotificationsSwitchTests : IAsyncLifetime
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

    private async Task<ApiFactory> StartAsync(IReadOnlyDictionary<string, string?> settings, Action<IServiceCollection>? configure = null)
    {
        var factory = NotificationTestSupport.NewFactory(settings, configure);
        _factories.Add(factory);
        factory.CreateClient().Dispose();
        await factory.ResetDatabaseAsync();
        return factory;
    }

    private static NotificationDispatchService Dispatcher(ApiFactory factory) =>
        factory.Services.GetServices<IHostedService>().OfType<NotificationDispatchService>().Single();

    private static async Task<HttpStatusCode> PurchaseAndPayAsync(ApiFactory factory)
    {
        using var scenario = new NotificationScenario(factory);
        var (eventId, typeId) = await scenario.ArrangeOnSaleAsync();
        var attendee = scenario.Attendee();
        var order = await scenario.PlaceResponseAsync(attendee, eventId, typeId, 1);
        order.StatusCode.ShouldBe(HttpStatusCode.Created);
        var orderId = (await NotificationScenario.Read(order))["data"]!["id"]!.GetValue<Guid>();
        return (await scenario.PayResponseAsync(attendee, orderId)).StatusCode;
    }

    [Fact]
    public async Task Off_does_no_dispatch_has_no_readiness_entry_no_counters_and_reads_no_template()
    {
        var reads = new CountingTemplateSource();
        var factory = await StartAsync(MessagingTestHelpers.MemorySettings(), services => services.AddSingleton<ITemplateSource>(reads));
        using var collector = new MeterCollector(factory.Services.GetRequiredService<NotificationTelemetry>().Meter);
        await NotificationTestSupport.SaveSettingsAsync(factory, TestData.OrganizerA);

        (await PurchaseAndPayAsync(factory)).ShouldBe(HttpStatusCode.OK);

        await factory.WaitUntilOutboxDrainedAsync();
        await MessagingTestHelpers.WaitUntilAsync(() => Task.FromResult(Dispatcher(factory).ExecuteTask?.IsCompletedSuccessfully == true), "the dispatch service to have ended");
        factory.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations.ShouldNotContain(r => r.Name == "notifications");
        (await NotificationTestSupport.RowsAsync(factory)).ShouldBeEmpty();
        (await MessagingTestHelpers.ConsumedAsync(factory.ConnectionString, "notifications")).ShouldBeEmpty("no consumer is subscribed while notifications are off");
        reads.Count.ShouldBe(0);
        foreach (var name in new[] { "notifications.messages", "notifications.send.duration" })
        {
            collector.Has(name).ShouldBeFalse($"{name} is not counted while notifications are off");
        }

        factory.Logs.Events.ShouldNotContain(e => e.RenderMessage().Contains("Notifications are on", StringComparison.Ordinal));
        using var client = factory.CreateClient();
        (await client.GetAsync("/health/ready", TestContext.Current.CancellationToken)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task On_registers_the_readiness_entry_and_logs_the_start_once()
    {
        var factory = await StartAsync(NotificationTestSupport.Settings());

        factory.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations.ShouldContain(r => r.Name == "notifications");
        var lines = await factory.Logs.WaitForAsync(events => events.Any(e => e.RenderMessage().Contains("Notifications are on", StringComparison.Ordinal)), TimeSpan.FromSeconds(10));
        lines.Count(e => e.RenderMessage().Contains("Notifications are on", StringComparison.Ordinal)).ShouldBe(1);
    }

    [Fact]
    public void Notifications_on_without_events_stop_the_start_naming_both_keys()
    {
        var factory = NotificationTestSupport.NewFactory(
            new Dictionary<string, string?>
            {
                ["Notifications:Enabled"] = "true",
                ["Notifications:Email:FromAddress"] = "tickets@acme.test",
                ["Notifications:Email:Smtp:Host"] = "127.0.0.1",
                ["Notifications:Email:Smtp:Security"] = "None",
            });
        _factories.Add(factory);

        var failure = Should.Throw<Exception>(() => factory.CreateClient());

        var text = string.Join(" | ", Chain(failure).Select(e => e.Message));
        text.ShouldContain("Notifications:Enabled");
        text.ShouldContain("Messaging:Enabled");
    }

    [Fact]
    public async Task On_with_the_provider_unreachable_starts_and_serves_as_before()
    {
        var settings = NotificationTestSupport.Settings(PostgresFixture.Current.UnreachableSmtpProxy.Port);
        var factory = await StartAsync(settings);
        await NotificationTestSupport.SaveSettingsAsync(factory, TestData.OrganizerA);

        (await PurchaseAndPayAsync(factory)).ShouldBe(HttpStatusCode.OK);

        using var client = factory.CreateClient();
        (await client.GetAsync("/health/ready", TestContext.Current.CancellationToken)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await MessagingTestHelpers.WaitUntilAsync(
            async () => (await NotificationTestSupport.RowsAsync(factory)).Any(r => r.Channel == "email" && r.Status == "retrying"), "the confirmation to be retrying");
    }

    [Fact]
    public async Task An_api_only_copy_sends_nothing_and_says_so_in_one_log_line()
    {
        var factory = await StartAsync(NotificationTestSupport.Settings(more: ("Messaging:WorkersEnabled", "false")));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ITenantScopeFactory>().RunAsync(TestData.OrganizerA, "api-only", async provider =>
            {
                var now = DateTimeOffset.UtcNow;
                var id = Guid.CreateVersion7();
                await provider.GetRequiredService<INotificationStore>().PlanAsync(
                    [new NotificationMessage(id, TestData.OrganizerA, Guid.CreateVersion7(), "order-paid", "email", "attendee", id.ToString(), "a***@e***.com", "k", null, "queued", 0, now.AddSeconds(-5), null, now, null, now.AddHours(1))],
                    CancellationToken.None);
                return 0;
            });
        }

        await MessagingTestHelpers.WaitUntilAsync(() => Task.FromResult(Dispatcher(factory).ExecuteTask?.IsCompletedSuccessfully == true), "the dispatch service to have ended");
        var lines = await factory.Logs.WaitForAsync(events => events.Any(e => e.RenderMessage().Contains("nothing is sent from this copy", StringComparison.Ordinal)), TimeSpan.FromSeconds(10));

        lines.Count(e => e.RenderMessage().Contains("nothing is sent from this copy", StringComparison.Ordinal)).ShouldBe(1);
        (await NotificationTestSupport.RowsAsync(factory)).ShouldHaveSingleItem().Status.ShouldBe("queued");
    }

    private static IEnumerable<Exception> Chain(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            yield return current;
        }
    }

    private sealed class CountingTemplateSource : ITemplateSource
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public string? Read(string relativePath)
        {
            Interlocked.Increment(ref _count);
            return null;
        }
    }
}
