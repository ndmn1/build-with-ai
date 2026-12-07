using System.Net;
using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Health;

/// <summary>US1-2, OBS-04: liveness and readiness, with details only for internal callers.</summary>
public sealed class HealthCheckTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    [Fact]
    public async Task Live_returns_200_healthy_without_an_envelope()
    {
        var response = await AnonymousClient.GetAsync("/health/live");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).ShouldBe("Healthy");
    }

    [Fact]
    public async Task Ready_returns_200_when_the_database_is_up()
    {
        await SettleAsync();
        var response = await AnonymousClient.GetAsync("/health/ready");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).ShouldBe(MessagingTestMode.ExpectedReadiness);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    public async Task Ready_returns_detailed_json_to_internal_callers(string callerIp)
    {
        await SettleAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/ready");
        request.Headers.Add(ApiFactory.TestRemoteIpHeader, callerIp);

        var response = await AnonymousClient.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/json");
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        body["status"]!.GetValue<string>().ShouldBe(MessagingTestMode.ExpectedReadiness);
        var checks = body["checks"]!.AsObject();
        var expected = new List<string> { "database", "payment-provider" };
        if (Factory.CacheEnabled)
        {
            expected.Add("cache");
        }

        if (Factory.MessagingMode != MessagingTestMode.Off)
        {
            expected.AddRange(["messaging", "notifications", "live"]);
        }

        checks.Select(c => c.Key).ShouldBe(expected, ignoreOrder: true);
        foreach (var check in checks)
        {
            var status = check.Value!["status"]!.GetValue<string>();
            if (Factory.MessagingMode == MessagingTestMode.Unreachable && check.Key is "messaging" or "notifications" or "live")
            {
                status.ShouldBeOneOf("Healthy", "Degraded");
            }
            else
            {
                status.ShouldBe("Healthy");
            }

            check.Value["durationMs"].ShouldNotBeNull();
        }

        body["data"].ShouldBeNull();
    }

    [Theory]
    [InlineData("203.0.113.5")]
    [InlineData(null)]
    public async Task Ready_returns_plain_text_to_other_callers(string? callerIp)
    {
        await SettleAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/ready");
        if (callerIp is not null)
        {
            request.Headers.Add(ApiFactory.TestRemoteIpHeader, callerIp);
        }

        var response = await AnonymousClient.SendAsync(request);

        response.Content.Headers.ContentType!.MediaType.ShouldBe("text/plain");
        (await response.Content.ReadAsStringAsync()).ShouldBe(MessagingTestMode.ExpectedReadiness);
    }

    // A host that has just started may still be connecting to its broker; the checks below are about the settled state.
    private async Task SettleAsync() =>
        await MessagingTestHelpers.WaitUntilAsync(
            async () => await (await AnonymousClient.GetAsync("/health/ready")).Content.ReadAsStringAsync() == MessagingTestMode.ExpectedReadiness,
            "readiness to settle",
            TimeSpan.FromSeconds(30));
}
