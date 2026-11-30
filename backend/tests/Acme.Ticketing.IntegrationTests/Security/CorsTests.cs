using System.Globalization;
using System.Net;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Security;

/// <summary>
/// US6 (FR-122, FR-123, SC-106; contracts/security-http.md "Cross-site browser access"): only configured origins
/// may call the service from a browser; other origins get no permission headers, and their preflights are
/// answered before authentication and rate limiting without an error log.
/// </summary>
public sealed class CorsTests
{
    private const string Listed = "https://portal.acme.example";
    private const string Unlisted = "https://evil.example";

    [Fact]
    public async Task A_listed_origins_preflight_gets_the_permission_headers()
    {
        await using var factory = Factory(Listed);
        using var client = factory.CreateClient();

        var response = await client.SendAsync(Preflight(Listed, "PUT", "authorization,content-type,x-correlation-id"));

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        Header(response, "Access-Control-Allow-Origin").ShouldBe(Listed);
        Header(response, "Access-Control-Allow-Methods").Split(',', StringSplitOptions.TrimEntries)
            .ShouldBe(["GET", "POST", "PUT", "DELETE"], ignoreOrder: true);
        Header(response, "Access-Control-Allow-Headers").Split(',', StringSplitOptions.TrimEntries).Select(h => h.ToLowerInvariant())
            .ShouldBe(["authorization", "content-type", "x-correlation-id"], ignoreOrder: true);
        Header(response, "Access-Control-Max-Age").ShouldBe("600");
        response.Headers.Contains("Access-Control-Allow-Credentials").ShouldBeFalse();
    }

    [Fact]
    public async Task A_listed_origins_actual_request_can_read_the_response_and_its_headers()
    {
        await using var factory = Factory(Listed);
        using var client = factory.CreateClient(TestTokens.DefaultAdmin());
        await factory.ResetDatabaseAsync();

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/events");
        request.Headers.Add("Origin", Listed);
        var response = await client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        Header(response, "Access-Control-Allow-Origin").ShouldBe(Listed);
        Header(response, "Access-Control-Expose-Headers").Split(',', StringSplitOptions.TrimEntries)
            .ShouldBe(["X-Correlation-ID", "Location", "Retry-After", "api-supported-versions"], ignoreOrder: true);
        response.Headers.Vary.ShouldContain("Origin");
    }

    [Fact]
    public async Task An_unlisted_origin_gets_no_permission_headers()
    {
        await using var factory = Factory(Listed);
        using var client = factory.CreateClient(TestTokens.DefaultAdmin());
        await factory.ResetDatabaseAsync();

        var preflight = await client.SendAsync(Preflight(Unlisted, "DELETE", "authorization"));
        using var actual = new HttpRequestMessage(HttpMethod.Get, "/api/v1/events");
        actual.Headers.Add("Origin", Unlisted);
        var response = await client.SendAsync(actual);

        preflight.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        AccessControlHeaders(preflight).ShouldBeEmpty();
        AccessControlHeaders(response).ShouldBeEmpty();
    }

    [Fact]
    public async Task Preflights_are_never_refused_rate_limited_or_logged_as_errors()
    {
        await using var factory = Factory(Listed, ("RateLimiting:Anonymous:PermitLimit", "1"));
        using var client = factory.CreateClient();

        for (var i = 0; i < 5; i++)
        {
            foreach (var origin in new[] { Listed, Unlisted })
            {
                var correlationId = $"preflight-{origin.Length}-{i}";
                using var preflight = Preflight(origin, "POST", "authorization,content-type");
                preflight.Headers.Add("X-Correlation-ID", correlationId);
                preflight.Headers.Add(ApiFactory.TestRemoteIpHeader, "10.9.0.1");

                var response = await client.SendAsync(preflight);

                response.StatusCode.ShouldBe(HttpStatusCode.NoContent, $"{origin} #{i}");
                factory.Logs.ErrorsFor(correlationId).ShouldBeEmpty();
            }
        }
    }

    [Fact]
    public async Task With_no_configured_origins_no_origin_is_permitted()
    {
        await using var factory = new ApiFactory(new ApiFactoryOptions());
        using var client = factory.CreateClient();

        var preflight = await client.SendAsync(Preflight(Listed, "GET", "authorization"));

        AccessControlHeaders(preflight).ShouldBeEmpty();
    }

    [Fact]
    public async Task Credentials_are_allowed_only_when_configured()
    {
        await using var factory = Factory(Listed, ("Cors:AllowCredentials", "true"), ("Cors:PreflightMaxAgeSeconds", "120"));
        using var client = factory.CreateClient();

        var preflight = await client.SendAsync(Preflight(Listed, "GET", "authorization"));

        Header(preflight, "Access-Control-Allow-Credentials").ShouldBe("true");
        Header(preflight, "Access-Control-Max-Age").ShouldBe(120.ToString(CultureInfo.InvariantCulture));
    }

    private static ApiFactory Factory(string origin, params (string Key, string Value)[] extra)
    {
        var settings = new Dictionary<string, string?> { ["Cors:AllowedOrigins:0"] = origin };
        foreach (var (key, value) in extra)
        {
            settings[key] = value;
        }

        return new ApiFactory(new ApiFactoryOptions { Settings = settings });
    }

    private static HttpRequestMessage Preflight(string origin, string method, string headers)
    {
        var request = new HttpRequestMessage(HttpMethod.Options, "/api/v1/events");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", method);
        request.Headers.Add("Access-Control-Request-Headers", headers);
        return request;
    }

    private static string Header(HttpResponseMessage response, string name) =>
        string.Join(",", response.Headers.TryGetValues(name, out var values) ? values : []);

    private static List<string> AccessControlHeaders(HttpResponseMessage response) =>
        [.. response.Headers.Select(h => h.Key).Where(k => k.StartsWith("Access-Control-", StringComparison.OrdinalIgnoreCase))];
}
