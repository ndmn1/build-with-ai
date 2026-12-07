using System.Net;
using System.Text.Json.Nodes;
using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Infrastructure.Messaging;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Acme.Ticketing.IntegrationTests.Messaging;

/// <summary>
/// FR-1234 and OBS-04: the <c>messaging</c> readiness entry is Healthy with the broker up and no lag, and only ever Degraded (readiness stays
/// 200) when the broker is cut, the breaker is open or the oldest unpublished row is older than <c>LagWarnSeconds</c>; the outbox gauges move.
/// </summary>
public sealed class MessagingHealthTests : IAsyncLifetime
{
    private readonly PublisherControl _control = new();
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

    private async Task<ApiFactory> StartAsync(bool workers = true, params (string Key, string? Value)[] settings)
    {
        var factory = new ApiFactory(new ApiFactoryOptions
        {
            MessagingMode = MessagingTestMode.Off,
            Settings = MessagingTestHelpers.MemorySettings(workers, settings),
            ConfigureServices = services => services.UseControllablePublisher(_control),
        });
        _factories.Add(factory);
        factory.CreateClient().Dispose();
        await factory.ResetDatabaseAsync();
        return factory;
    }

    private static async Task<(HttpStatusCode Status, string Messaging)> ReadinessAsync(ApiFactory factory)
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/ready");
        request.Headers.Add(ApiFactory.TestRemoteIpHeader, "127.0.0.1");
        var response = await client.SendAsync(request);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        return (response.StatusCode, body["checks"]!["messaging"]!["status"]!.GetValue<string>());
    }

    private static Task WaitForStatusAsync(ApiFactory factory, string status) =>
        MessagingTestHelpers.WaitUntilAsync(async () => (await ReadinessAsync(factory)).Messaging == status, $"messaging to be {status}");

    [Fact]
    public async Task Messaging_is_healthy_with_the_broker_up_and_no_lag()
    {
        var factory = await StartAsync();

        await OutboxRows.InsertAsync(factory.ConnectionString, TestData.OrganizerA);
        await factory.WaitUntilOutboxDrainedAsync();

        var (status, messaging) = await ReadinessAsync(factory);
        status.ShouldBe(HttpStatusCode.OK);
        messaging.ShouldBe("Healthy");
    }

    [Fact]
    public async Task A_cut_broker_makes_messaging_degraded_never_unhealthy_and_readiness_stays_200_until_it_recovers()
    {
        var factory = await StartAsync();
        _control.Fail = true;

        await OutboxRows.InsertAsync(factory.ConnectionString, TestData.OrganizerA);
        await WaitForStatusAsync(factory, "Degraded");

        (await ReadinessAsync(factory)).Status.ShouldBe(HttpStatusCode.OK);

        _control.Fail = false;
        await factory.WaitUntilOutboxDrainedAsync();
        await WaitForStatusAsync(factory, "Healthy");
    }

    [Fact]
    public async Task An_open_breaker_makes_messaging_degraded_even_while_the_broker_answers_again()
    {
        var factory = await StartAsync(true, ("Messaging:Outbox:BreakerFailures", "1"), ("Messaging:Outbox:BreakerOpenSeconds", "600"));
        var state = factory.Services.GetRequiredService<MessagingState>();
        _control.Fail = true;
        await OutboxRows.InsertAsync(factory.ConnectionString, TestData.OrganizerA);
        await MessagingTestHelpers.WaitUntilAsync(() => Task.FromResult(state.Breaker.IsOpen), "the breaker to open");

        _control.Fail = false;

        state.Breaker.IsOpen.ShouldBeTrue();
        var (status, messaging) = await ReadinessAsync(factory);
        status.ShouldBe(HttpStatusCode.OK);
        messaging.ShouldBe("Degraded");
    }

    [Fact]
    public async Task A_relay_that_lags_behind_the_limit_makes_messaging_degraded_until_the_row_is_published()
    {
        var factory = await StartAsync(workers: false, ("Messaging:Outbox:LagWarnSeconds", "5"));
        var id = await OutboxRows.InsertAsync(factory.ConnectionString, TestData.OrganizerA);
        (await ReadinessAsync(factory)).Messaging.ShouldBe("Healthy");

        await OrderTestHelpers.ExecuteAsync(factory.ConnectionString, $"UPDATE outbox_messages SET occurred_at = now() - interval '30 seconds' WHERE id = '{id}'");

        (await ReadinessAsync(factory)).Messaging.ShouldBe("Degraded");

        await OrderTestHelpers.ExecuteAsync(factory.ConnectionString, $"UPDATE outbox_messages SET published_at = now() WHERE id = '{id}'");
        (await ReadinessAsync(factory)).Messaging.ShouldBe("Healthy");
    }

    [Fact]
    public async Task The_pending_and_oldest_age_gauges_move_with_the_outbox()
    {
        var factory = await StartAsync();
        using var collector = new MeterCollector(factory.Services.GetRequiredService<MessagingTelemetry>().Meter);
        _control.Fail = true;

        var ids = await OutboxRows.InsertManyAsync(factory.ConnectionString, TestData.OrganizerA, 3);
        await OrderTestHelpers.ExecuteAsync(factory.ConnectionString, "UPDATE outbox_messages SET occurred_at = now() - interval '20 seconds'");

        await MessagingTestHelpers.WaitUntilAsync(() => Task.FromResult(collector.Value("messaging.outbox.pending") == 3), "the pending gauge to read 3");
        await MessagingTestHelpers.WaitUntilAsync(() => Task.FromResult(collector.Value("messaging.outbox.oldest_age") >= 19), "the oldest age gauge to grow");
        ids.Count.ShouldBe(3);

        _control.Fail = false;
        await factory.WaitUntilOutboxDrainedAsync();
        await MessagingTestHelpers.WaitUntilAsync(() => Task.FromResult(collector.Value("messaging.outbox.pending") == 0), "the pending gauge to read 0");
        collector.Value("messaging.outbox.oldest_age").ShouldBe(0);
    }
}
