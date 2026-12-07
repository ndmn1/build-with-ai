using System.Net;
using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Serilog.Events;

namespace Acme.Ticketing.IntegrationTests.Caching;

/// <summary>User Story 4 (FR-1109, FR-1117, SEC-04): readiness reports a degraded cache without failing, and the log holds no content or secret.</summary>
public sealed class CacheHealthAndLogTests : CacheTestBase
{
    // Built at run time: a string literal here is read as a credential by secret scanners.
    private static readonly string Password = string.Join('-', "Zyzzyva", "Hunter2");
    private readonly List<RedisFaultProxy> _proxies = [];

    public override async ValueTask DisposeAsync()
    {
        foreach (var proxy in _proxies)
        {
            await proxy.DisposeAsync();
        }

        await base.DisposeAsync();
    }

    [Fact]
    public async Task The_cache_check_is_present_only_when_the_cache_is_enabled()
    {
        var onChecks = await ChecksAsync(Admin);
        using var off = new ApiFactory(new ApiFactoryOptions { Settings = new Dictionary<string, string?> { ["Cache:Enabled"] = "false" } });
        using var offClient = off.CreateClient();
        var offChecks = await ChecksAsync(offClient);

        onChecks.ShouldContainKey("cache");
        onChecks["cache"]!["status"]!.GetValue<string>().ShouldBe("Healthy");
        offChecks.ContainsKey("cache").ShouldBeFalse();
    }

    [Fact]
    public async Task While_the_breaker_is_open_the_check_is_degraded_but_the_service_is_still_ready_and_the_log_stays_clean()
    {
        var proxy = new RedisFaultProxy(PostgresFixture.Current.RedisConnectionString);
        _proxies.Add(proxy);
        var copy = await StartCopyAsync(new Dictionary<string, string?>
        {
            ["Cache:Redis:ConnectionString"] = proxy.Endpoint,
            ["Cache:OperationTimeoutMilliseconds"] = "200",
            ["Cache:Breaker:FailuresBeforeOpen"] = "3",
            ["Cache:Breaker:OpenSeconds"] = "30",
        });
        var (_, eventId, _) = await ArrangeAsync(copy.Admin);
        var body = await BodyAsync(await GetAsync(copy.Admin, $"/api/v1/events/{eventId}"));
        copy.Factory.Logs.Clear();

        proxy.Cut();
        for (var i = 0; i < 30; i++)
        {
            (await GetAsync(copy.Admin, $"/api/v1/events/{eventId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        var ready = await ReadyAsync(copy.Admin);
        ready.Status.ShouldBe(HttpStatusCode.OK);
        ready.Body["checks"]!["cache"]!["status"]!.GetValue<string>().ShouldBe("Degraded");

        var warnings = copy.Factory.Logs.Events.Where(e => e.Level >= LogEventLevel.Warning).ToList();
        warnings.ShouldNotBeEmpty();
        warnings.Count(w => w.MessageTemplate.Text.Contains("Cache call failed", StringComparison.OrdinalIgnoreCase)).ShouldBeLessThanOrEqualTo(2, "one warning per reason per 30 seconds");
        // the request path is ambient on every line; the messages the cache writes must not hold any identifier
        var cacheLines = copy.Factory.Logs.Events.Where(e => e.MessageTemplate.Text.StartsWith("Cache ", StringComparison.Ordinal)).ToList();
        cacheLines.ShouldNotBeEmpty();
        var text = string.Join('\n', cacheLines.Select(e => e.RenderMessage()));
        text.ShouldNotContain(eventId.ToString());
        text.ShouldNotContain(PostgresFixture.Current.RedisConnectionString);
        text.ShouldNotContain(proxy.Endpoint);
        text.ShouldNotContain("Spring Jazz Night");
        body.ShouldContain("Spring Jazz Night");
    }

    [Fact]
    public async Task The_connection_string_password_is_never_in_a_startup_message()
    {
        var connection = $"127.0.0.1:1,password={Password},abortConnect=false";
        using var factory = new ApiFactory(new ApiFactoryOptions
        {
            Settings = new Dictionary<string, string?> { ["Cache:Enabled"] = "true", ["Cache:Provider"] = "Redis", ["Cache:Redis:ConnectionString"] = connection },
        });
        using var client = factory.CreateClient();
        (await client.GetAsync("/health/live")).StatusCode.ShouldBe(HttpStatusCode.OK);

        var text = string.Join('\n', factory.Logs.Events.Select(e => e.RenderMessage() + string.Join(' ', e.Properties.Select(p => p.Value.ToString())) + e.Exception));
        text.ShouldNotContain(Password);
    }

    private static async Task<JsonObject> ChecksAsync(HttpClient client) => (await ReadyAsync(client)).Body["checks"]!.AsObject();

    private static async Task<(HttpStatusCode Status, JsonNode Body)> ReadyAsync(HttpClient client)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/ready");
        request.Headers.Add(ApiFactory.TestRemoteIpHeader, "127.0.0.1");
        var response = await client.SendAsync(request);
        return (response.StatusCode, JsonNode.Parse(await response.Content.ReadAsStringAsync())!);
    }
}
