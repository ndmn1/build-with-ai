using System.Net;
using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Acme.Ticketing.IntegrationTests.Notifications;
using Microsoft.Extensions.DependencyInjection;
using static Acme.Ticketing.IntegrationTests.Live.LiveTestSupport;

namespace Acme.Ticketing.IntegrationTests.Live;

/// <summary>
/// T083, FR-1232, FR-1234 and FR-1231 with the fault proxy in front of Redis: with the backplane cut every business request answers as usual,
/// updates are dropped as <c>backplane</c> and counted, the <c>live</c> readiness entry is Degraded while the service stays ready, and after
/// <c>Restore()</c> a <c>resync</c> reaches subscribers. Off: no hub route and no live counter.
/// </summary>
public sealed class LiveOutageTests : IAsyncLifetime
{
    private readonly List<ApiFactory> _factories = [];
    private readonly List<RedisFaultProxy> _proxies = [];
    private readonly LiveCounters _counters = new();

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        _counters.Dispose();
        foreach (var factory in _factories)
        {
            await factory.DisposeAsync();
        }

        foreach (var proxy in _proxies)
        {
            await proxy.DisposeAsync();
        }
    }

    private async Task<(ApiFactory Factory, RedisFaultProxy Proxy)> StartAsync()
    {
        var proxy = new RedisFaultProxy(PostgresFixture.Current.RedisConnectionString);
        _proxies.Add(proxy);
        var factory = NewFactory(Settings(
            ("Live:Backplane:Provider", "Redis"),
            ("Live:Backplane:ConnectionString", proxy.Endpoint),
            ("Live:SendTimeoutMilliseconds", "500")));
        _factories.Add(factory);
        factory.CreateClient().Dispose();
        await factory.ResetDatabaseAsync();
        return (factory, proxy);
    }

    private static async Task<(HttpStatusCode Status, string Live)> ReadinessAsync(ApiFactory factory)
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/ready");
        request.Headers.Add(ApiFactory.TestRemoteIpHeader, "127.0.0.1");
        var response = await client.SendAsync(request);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        return (response.StatusCode, body["checks"]!["live"]!["status"]!.GetValue<string>());
    }

    private static Task WaitForStatusAsync(ApiFactory factory, string status) =>
        MessagingTestHelpers.WaitUntilAsync(async () => (await ReadinessAsync(factory)).Live == status, $"live to be {status}");

    [Fact]
    public async Task With_redis_cut_business_requests_answer_as_usual_updates_are_dropped_and_after_restore_a_resync_arrives()
    {
        var (factory, proxy) = await StartAsync();
        using var scenario = Scenario(factory);
        var (eventId, typeId) = await scenario.ArrangeOnSaleAsync(100);
        await using var client = await ConnectAsync(factory, TestTokens.OrganizerAdmin);
        var attendee = scenario.Attendee();

        // Healthy first: an update arrives and live is Healthy.
        var first = await scenario.PlaceAsync(attendee, eventId, typeId, 1);
        await scenario.PayAsync(attendee, first);
        (await client.WaitForAsync("orders", where: m => m.Text("change") == "paid")).ShouldNotBeEmpty();
        (await ReadinessAsync(factory)).ShouldBe((HttpStatusCode.OK, "Healthy"));

        proxy.Cut();
        var second = await scenario.PlaceAsync(attendee, eventId, typeId, 1);
        await scenario.PayAsync(attendee, second);

        await MessagingTestHelpers.WaitUntilAsync(() => Task.FromResult(_counters.Sum("live.updates.dropped", "reason=backplane") >= 1), "an update to be dropped as backplane");
        await WaitForStatusAsync(factory, "Degraded");
        (await ReadinessAsync(factory)).Status.ShouldBe(HttpStatusCode.OK);
        (await factory.CreateClient(TestTokens.DefaultAdmin()).GetAsync("/api/v1/events")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var resyncsBefore = client.Of("resync").Count;

        proxy.Restore();

        await client.WaitForAsync("resync", resyncsBefore + 1, timeout: TimeSpan.FromSeconds(60));
        await WaitForStatusAsync(factory, "Healthy");
    }

    [Fact]
    public async Task A_backplane_that_is_down_at_start_does_not_stop_the_service_and_live_is_degraded()
    {
        var proxy = new RedisFaultProxy(PostgresFixture.Current.RedisConnectionString);
        _proxies.Add(proxy);
        proxy.Cut();
        var factory = NewFactory(Settings(("Live:Backplane:Provider", "Redis"), ("Live:Backplane:ConnectionString", proxy.Endpoint)));
        _factories.Add(factory);

        using var client = factory.CreateClient(TestTokens.DefaultAdmin());
        (await client.GetAsync("/api/v1/events")).StatusCode.ShouldBe(HttpStatusCode.OK);

        await WaitForStatusAsync(factory, "Degraded");
        (await ReadinessAsync(factory)).Status.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task While_off_there_is_no_hub_route_no_live_counter_and_no_live_readiness_entry()
    {
        var factory = new ApiFactory(new ApiFactoryOptions { MessagingMode = MessagingTestMode.Off, Settings = MessagingTestHelpers.MemorySettings(true) });
        _factories.Add(factory);
        using var scenario = Scenario(factory);
        factory.CreateClient().Dispose();
        await factory.ResetDatabaseAsync();
        var (eventId, typeId) = await scenario.ArrangeOnSaleAsync(100);

        var attendee = scenario.Attendee();
        var orderId = await scenario.PlaceAsync(attendee, eventId, typeId, 1);
        await scenario.PayAsync(attendee, orderId);
        await factory.WaitUntilOutboxDrainedAsync();

        factory.Services.GetServices<Microsoft.AspNetCore.Routing.EndpointDataSource>()
            .SelectMany(s => s.Endpoints)
            .Select(e => e.DisplayName ?? string.Empty)
            .ShouldNotContain(name => name.Contains("LiveHub", StringComparison.Ordinal));
        _counters.Seen("live.updates.sent").ShouldBeFalse();
        _counters.Seen("live.subscribers").ShouldBeFalse();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/ready");
        request.Headers.Add(ApiFactory.TestRemoteIpHeader, "127.0.0.1");
        using var client = factory.CreateClient();
        var body = JsonNode.Parse(await (await client.SendAsync(request)).Content.ReadAsStringAsync())!;
        body["checks"]!.AsObject().ContainsKey("live").ShouldBeFalse();
    }
}
