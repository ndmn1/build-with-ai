using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Acme.Ticketing.Api.Infrastructure;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Serilog.Events;

namespace Acme.Ticketing.IntegrationTests.Observability;

/// <summary>
/// US6-3, US6-4, SC-002, API-06, API-07: every error path returns ProblemDetails with traceId and
/// correlationId, and is logged exactly once (Warning for 4xx, Error for 5xx).
/// </summary>
public sealed class ErrorFormatTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    private const int OneMegabyte = 1_048_576;

    [Fact]
    public async Task Validation_error_400()
    {
        await AssertProblemAsync(
            () => Client.PostAsJsonAsync("/api/v1/events", new { title = " ", startsAt = DateTimeOffset.UtcNow.AddDays(1), endsAt = DateTimeOffset.UtcNow.AddDays(2) }),
            HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Malformed_json_400()
    {
        await AssertProblemAsync(() => Client.PostAsync("/api/v1/events", JsonContent("{ nope")), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Unknown_route_404()
    {
        await AssertProblemAsync(() => Client.GetAsync("/api/v1/nope"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Unknown_event_404()
    {
        await AssertProblemAsync(() => Client.GetAsync($"/api/v1/events/{Guid.CreateVersion7()}"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Wrong_method_405_with_allow_header()
    {
        var response = await AssertProblemAsync(
            () => Client.SendAsync(new HttpRequestMessage(HttpMethod.Patch, "/api/v1/events")),
            HttpStatusCode.MethodNotAllowed);

        response.Content.Headers.Allow.ShouldContain("GET");
        response.Content.Headers.Allow.ShouldContain("POST");
    }

    [Fact]
    public async Task Stale_update_409()
    {
        var created = await CreateEventAsync();
        var start = DateTimeOffset.UtcNow.AddDays(5);

        await AssertProblemAsync(
            () => Client.PutAsJsonAsync($"/api/v1/events/{created["id"]}", new { title = "x", startsAt = start, endsAt = start.AddHours(1), version = 99 }),
            HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Body_over_the_limit_413()
    {
        await AssertProblemAsync(() => Client.PostAsync("/api/test/echo", JsonOfSize(OneMegabyte + 1)), HttpStatusCode.RequestEntityTooLarge);
    }

    [Fact]
    public async Task An_endpoint_can_raise_its_body_limit()
    {
        var response = await Client.PostAsync("/api/test/echo-large", JsonOfSize(OneMegabyte + (OneMegabyte / 2)));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_body_at_the_limit_is_accepted()
    {
        var response = await Client.PostAsync("/api/test/echo", JsonOfSize(OneMegabyte));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Wrong_media_type_415()
    {
        await AssertProblemAsync(
            () => Client.PostAsync("/api/v1/events", new StringContent("title=x", Encoding.UTF8, "text/plain")),
            HttpStatusCode.UnsupportedMediaType);
    }

    [Fact]
    public async Task Unexpected_failure_500()
    {
        var response = await AssertProblemAsync(() => Client.GetAsync("/api/test/throw"), HttpStatusCode.InternalServerError);

        var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        problem["title"]!.GetValue<string>().ShouldBe(GlobalExceptionHandler.UnexpectedErrorTitle);
    }

    [Fact]
    public async Task Production_500_hides_exception_details()
    {
        await using var production = new ApiFactory(new ApiFactoryOptions { Environment = "Production" });
        using var client = production.CreateClient(TestTokens.DefaultAdmin());

        var response = await client.GetAsync("/api/test/throw");

        response.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        var body = await response.Content.ReadAsStringAsync();
        body.ShouldNotContain(TestOnlyController.SecretInException);
        body.ShouldNotContain("hunter2");
        body.ShouldNotContain("SELECT", Case.Insensitive);
        body.ShouldNotContain("InvalidOperationException");
        body.ShouldNotContain(" at ");
        JsonNode.Parse(body)!["title"]!.GetValue<string>().ShouldBe(GlobalExceptionHandler.UnexpectedErrorTitle);
    }

    [Fact]
    public async Task Request_timeout_504()
    {
        await using var timeouts = new ApiFactory(new ApiFactoryOptions
        {
            // The payment timeout must stay below the request timeout (feature 004 timeout order).
            Settings = new Dictionary<string, string?> { ["RequestLimits:TimeoutSeconds"] = "2", ["Payments:TimeoutSeconds"] = "1" },
        });
        using var client = timeouts.CreateClient(TestTokens.DefaultAdmin());

        var response = await AssertProblemAsync(() => client.GetAsync("/api/test/slow"), HttpStatusCode.GatewayTimeout, timeouts);

        response.StatusCode.ShouldBe(HttpStatusCode.GatewayTimeout);
    }

    private Task<HttpResponseMessage> AssertProblemAsync(Func<Task<HttpResponseMessage>> send, HttpStatusCode expected) =>
        AssertProblemAsync(send, expected, Factory);

    private static async Task<HttpResponseMessage> AssertProblemAsync(Func<Task<HttpResponseMessage>> send, HttpStatusCode expected, ApiFactory target)
    {
        target.Logs.Clear();
        var response = await send();

        response.StatusCode.ShouldBe(expected);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        problem["status"]!.GetValue<int>().ShouldBe((int)expected);
        problem["title"]!.GetValue<string>().ShouldNotBeNullOrWhiteSpace();
        problem["traceId"]!.GetValue<string>().ShouldNotBeNullOrWhiteSpace();
        var correlationId = problem["correlationId"]!.GetValue<string>();
        correlationId.ShouldBe(CorrelationIdOf(response));

        // The access log line is written last, so once it is there the error log is too.
        await target.Logs.WaitForAsync(events => target.Logs.ForCorrelationId(correlationId).Any(e =>
            e.Properties.TryGetValue("SourceContext", out var s) && s.ToString().Contains("RequestLoggingMiddleware", StringComparison.Ordinal)));
        var errors = target.Logs.ErrorsFor(correlationId);
        errors.Count.ShouldBe(1, string.Join(Environment.NewLine, errors.Select(e => $"{e.Level} {e.RenderMessage()}")));
        errors[0].Level.ShouldBe((int)expected >= 500 ? LogEventLevel.Error : LogEventLevel.Warning);
        return response;
    }

    private static StringContent JsonContent(string json) => new(json, Encoding.UTF8, "application/json");

    /// <summary>A JSON document of exactly <paramref name="bytes"/> bytes, sent with its Content-Length.</summary>
    private static StringContent JsonOfSize(int bytes)
    {
        const string prefix = "{\"data\":\"";
        const string suffix = "\"}";
        var content = JsonContent(prefix + new string('x', bytes - prefix.Length - suffix.Length) + suffix);
        content.Headers.ContentLength.ShouldBe(bytes);
        return content;
    }
}
