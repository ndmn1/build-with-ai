using System.Net;
using System.Net.Http.Json;
using System.Text;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Acme.Ticketing.IntegrationTests.Observability;

/// <summary>US6-7, API-13: security headers, cache control, version reporting, HTTPS redirect and HSTS.</summary>
public sealed class SecurityHeadersTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    [Fact]
    public async Task Every_response_has_nosniff_and_every_api_response_has_no_store()
    {
        var created = await CreateEventAsync();
        var start = DateTimeOffset.UtcNow.AddDays(5);
        var responses = new Dictionary<string, HttpResponseMessage>
        {
            ["list 200"] = await Client.GetAsync("/api/v1/events"),
            ["unknown event 404"] = await Client.GetAsync($"/api/v1/events/{Guid.CreateVersion7()}"),
            ["stale 409"] = await Client.PutAsJsonAsync($"/api/v1/events/{created["id"]}", new { title = "x", startsAt = start, endsAt = start.AddHours(1), version = 9 }),
            ["too large 413"] = await Client.PostAsync("/api/test/echo", new StringContent($"\"{new string('x', 1_100_000)}\"", Encoding.UTF8, "application/json")),
            ["failure 500"] = await Client.GetAsync("/api/test/throw"),
        };

        foreach (var (name, response) in responses)
        {
            response.Headers.GetValues("X-Content-Type-Options").ShouldBe(["nosniff"], name);
            response.Headers.CacheControl!.ToString().ShouldBe("no-store", name);
        }

        (await Client.GetAsync("/health/live")).Headers.GetValues("X-Content-Type-Options").ShouldBe(["nosniff"]);
    }

    [Fact]
    public async Task Versioned_endpoints_report_supported_versions()
    {
        var response = await Client.GetAsync("/api/v1/events");

        response.Headers.GetValues("api-supported-versions").ShouldBe(["1.0"]);
    }

    [Fact]
    public async Task Outside_development_plain_http_is_redirected_and_https_gets_hsts()
    {
        await using var staging = new ApiFactory(new ApiFactoryOptions
        {
            Environment = "Staging",
            Settings = new Dictionary<string, string?> { ["HttpsRedirection:HttpsPort"] = "443" },
        });

        using var http = staging.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("http://api.test"), AllowAutoRedirect = false });
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", TestTokens.DefaultAdmin());
        var redirect = await http.GetAsync("/api/v1/events");
        redirect.StatusCode.ShouldBe(HttpStatusCode.TemporaryRedirect);
        redirect.Headers.Location.ShouldBe(new Uri("https://api.test/api/v1/events"));

        using var https = staging.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://api.test"), AllowAutoRedirect = false });
        https.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", TestTokens.DefaultAdmin());
        var secure = await https.GetAsync("/api/v1/events");
        secure.StatusCode.ShouldBe(HttpStatusCode.OK);
        secure.Headers.Contains("Strict-Transport-Security").ShouldBeTrue();
    }

    [Fact]
    public async Task Development_neither_redirects_nor_sends_hsts()
    {
        await using var development = new ApiFactory(new ApiFactoryOptions
        {
            Environment = "Development",
            Settings = new Dictionary<string, string?> { ["HttpsRedirection:HttpsPort"] = "443" },
        });

        using var http = development.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("http://api.test"), AllowAutoRedirect = false });
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", TestTokens.DefaultAdmin());
        var response = await http.GetAsync("/api/v1/events");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var https = development.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://api.test"), AllowAutoRedirect = false });
        https.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", TestTokens.DefaultAdmin());
        (await https.GetAsync("/api/v1/events")).Headers.Contains("Strict-Transport-Security").ShouldBeFalse();
    }
}
