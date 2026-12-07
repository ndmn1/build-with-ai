using System.Net;
using System.Net.Http.Json;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Health;

/// <summary>
/// FR-006, FR-019, research R15: with <c>ForwardedHeaders:Enabled</c>, only proxies in
/// <c>ForwardedHeaders:KnownNetworks</c> can set the client address, and the host is never forwarded.
/// </summary>
public sealed class ForwardedHeadersTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    private const string TrustedProxy = "10.20.30.40";

    [Fact]
    public async Task A_spoofed_forwarded_address_from_an_untrusted_caller_does_not_unlock_detailed_health()
    {
        await using var behindProxy = BehindProxy();
        using var client = behindProxy.CreateClient(TestTokens.DefaultAdmin());

        using var request = HealthRequest(callerIp: "203.0.113.5", forwardedFor: "127.0.0.1");

        var response = await client.SendAsync(request);

        response.Content.Headers.ContentType!.MediaType.ShouldBe("text/plain");
        (await response.Content.ReadAsStringAsync()).ShouldBe(MessagingTestMode.ExpectedReadiness);
    }

    [Fact]
    public async Task A_trusted_proxy_forwards_the_client_address()
    {
        await using var behindProxy = BehindProxy();
        using var client = behindProxy.CreateClient(TestTokens.DefaultAdmin());

        using var internalRequest = HealthRequest(callerIp: TrustedProxy, forwardedFor: "127.0.0.1");
        using var externalRequest = HealthRequest(callerIp: TrustedProxy, forwardedFor: "203.0.113.5");

        var internalClient = await client.SendAsync(internalRequest);
        var externalClient = await client.SendAsync(externalRequest);

        internalClient.Content.Headers.ContentType!.MediaType.ShouldBe("application/json");
        externalClient.Content.Headers.ContentType!.MediaType.ShouldBe("text/plain");
    }

    [Fact]
    public async Task A_forwarded_host_is_ignored_even_from_a_trusted_proxy()
    {
        await using var behindProxy = BehindProxy();
        using var client = behindProxy.CreateClient(TestTokens.DefaultAdmin());
        var start = DateTimeOffset.UtcNow.AddDays(10);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/events")
        {
            Content = JsonContent.Create(new { title = "Forwarded host", startsAt = start, endsAt = start.AddHours(1) }),
        };
        request.Headers.Add(ApiFactory.TestRemoteIpHeader, TrustedProxy);
        request.Headers.Add("X-Forwarded-Host", "attacker.example");

        var response = await client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        response.Headers.Location!.Host.ShouldBe("localhost");
    }

    private static ApiFactory BehindProxy() => new(new ApiFactoryOptions
    {
        Settings = new Dictionary<string, string?>
        {
            ["ForwardedHeaders:Enabled"] = "true",
            ["ForwardedHeaders:KnownNetworks:0"] = "10.20.30.0/24",
        },
    });

    private static HttpRequestMessage HealthRequest(string callerIp, string forwardedFor)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/health/ready");
        request.Headers.Add(ApiFactory.TestRemoteIpHeader, callerIp);
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        return request;
    }
}
