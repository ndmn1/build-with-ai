using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Observability;

/// <summary>
/// US6-5, OBS-01, OBS-03, SEC-05: outside Development every console line is JSON with the required
/// fields; sensitive values are masked; bodies are never logged; framework noise is suppressed.
/// Feature 002 (FR-125): a refused credential is logged once, without the token or what was wrong with it,
/// and an authenticated request's events carry the signed-in user; a 403 and a 429 are each logged once at
/// Warning without the token or its claim values.
/// </summary>
public sealed class LoggingTests : IAsyncLifetime
{
    private const string BodyMarker = "BODY-MARKER-9f2c";
    private const string SignedInUser = "logging-user-7c1e";
    private const string RefusedUser = "refused-user-4b2d";
    private const string RefusedDisplayName = "Refused Display Name";
    private const string RefusedCorrelationId = "logging-test-401";
    private const string ForbiddenDisplayName = "Forbidden Display Name";
    private const string ForbiddenCorrelationId = "logging-test-403";
    private const string LimitedDisplayName = "Limited Display Name";
    private const string LimitedCorrelationId = "logging-test-429";
    private static readonly Guid ClaimTenantId = ApiFactory.DefaultTenantId;

    private string _refusedToken = null!;
    private string _forbiddenToken = null!;
    private string _limitedToken = null!;
    private ApiFactory _limitedFactory = null!;

    private readonly StringWriter _console = new();
    private TextWriter _originalOut = null!;
    private ApiFactory _factory = null!;
    private List<JsonNode> _lines = null!;

    public async ValueTask InitializeAsync()
    {
        _originalOut = Console.Out;
        Console.SetOut(TextWriter.Synchronized(_console));

        _factory = new ApiFactory(new ApiFactoryOptions { Environment = "Staging" });
        using var client = _factory.CreateClient(TestTokens.For(SignedInUser, ApiFactory.DefaultTenantId, [TestTokens.OrganizerAdmin]));
        await _factory.ResetDatabaseAsync();

        _refusedToken = TestTokens.Create(new TestTokens.TokenSpec
        {
            UserId = RefusedUser,
            DisplayName = RefusedDisplayName,
            WrongSignature = true,
        });
        using (var refused = _factory.CreateClient(_refusedToken))
        using (var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/events"))
        {
            request.Headers.Add("X-Correlation-ID", RefusedCorrelationId);
            (await refused.SendAsync(request)).StatusCode.ShouldBe(System.Net.HttpStatusCode.Unauthorized);
        }

        // 403: door staff may not create events.
        _forbiddenToken = TestTokens.For(SignedInUser, ClaimTenantId, [TestTokens.DoorStaff], ForbiddenDisplayName);
        using (var forbidden = _factory.CreateClient(_forbiddenToken))
        using (var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/events"))
        {
            request.Headers.Add("X-Correlation-ID", ForbiddenCorrelationId);
            var forbiddenStart = DateTimeOffset.UtcNow.AddDays(3);
            request.Content = JsonContent.Create(new { title = "Forbidden", startsAt = forbiddenStart, endsAt = forbiddenStart.AddHours(1) });
            (await forbidden.SendAsync(request)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        using (var request = new HttpRequestMessage(HttpMethod.Get, "/api/test/log-sensitive"))
        {
            request.Headers.Add("X-Correlation-ID", "logging-test-1");
            (await client.SendAsync(request)).EnsureSuccessStatusCode();
        }

        var start = DateTimeOffset.UtcNow.AddDays(3);
        (await client.PostAsJsonAsync("/api/v1/events", new { title = BodyMarker, description = BodyMarker, startsAt = start, endsAt = start.AddHours(1) }))
            .EnsureSuccessStatusCode();
        await client.GetAsync($"/api/v1/events/{Guid.CreateVersion7()}");

        await _factory.Logs.WaitForAsync(events => events.Count(e => e.MessageTemplate.Text.StartsWith("HTTP", StringComparison.Ordinal)) >= 5);

        // 429: a factory of its own whose signed-in users get one request per window.
        _limitedFactory = new ApiFactory(new ApiFactoryOptions
        {
            Environment = "Staging",
            Settings = new Dictionary<string, string?>
            {
                ["RateLimiting:Authenticated:PermitLimit"] = "1",
                ["RateLimiting:Authenticated:WindowSeconds"] = 60.ToString(CultureInfo.InvariantCulture),
            },
        });
        _limitedToken = TestTokens.For(SignedInUser, ClaimTenantId, [TestTokens.EventManager], LimitedDisplayName);
        using (var limited = _limitedFactory.CreateClient(_limitedToken))
        {
            (await limited.GetAsync("/api/v1/events")).StatusCode.ShouldBe(HttpStatusCode.OK);
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/events");
            request.Headers.Add("X-Correlation-ID", LimitedCorrelationId);
            (await limited.SendAsync(request)).StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        }

        await _limitedFactory.Logs.WaitForAsync(events => events.Count(e => e.MessageTemplate.Text.StartsWith("HTTP", StringComparison.Ordinal)) >= 2);
        Console.Out.Flush();
        _lines = [.. _console.ToString()
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => line.StartsWith('{'))
            .Select(line => JsonNode.Parse(line)!)];
    }

    public async ValueTask DisposeAsync()
    {
        Console.SetOut(_originalOut);
        await _limitedFactory.DisposeAsync();
        await _factory.DisposeAsync();
    }

    [Fact]
    public void Every_line_is_json_with_timestamp_level_and_message()
    {
        _lines.ShouldNotBeEmpty();
        foreach (var line in _lines)
        {
            line["@t"].ShouldNotBeNull(line.ToJsonString());
            line["@l"].ShouldNotBeNull(line.ToJsonString());
            line["@m"].ShouldNotBeNull(line.ToJsonString());
            line["Environment"].ShouldNotBeNull(line.ToJsonString());
            line["Version"]!.GetValue<string>().ShouldNotBeNullOrWhiteSpace();
        }

        // Console.Out is process-wide: a host from another test that is still shutting down can write here too.
        // Only the hosts under test run as Staging, so the environment must be Staging for every line of theirs
        // and there must be such lines.
        _lines.Count(l => l["Environment"]!.GetValue<string>() == "Staging").ShouldBeGreaterThan(0);
    }

    [Fact]
    public void Request_lines_carry_correlation_trace_and_user()
    {
        var requestLines = _lines.Where(l => l["RequestPath"] is not null).ToList();

        requestLines.ShouldNotBeEmpty();
        foreach (var line in requestLines)
        {
            line["CorrelationId"]!.GetValue<string>().ShouldNotBeNullOrWhiteSpace(line.ToJsonString());
            line["TraceId"]!.GetValue<string>().ShouldMatch("^[0-9a-f]{32}$");
            line["UserId"]!.GetValue<string>().ShouldNotBeNullOrWhiteSpace(line.ToJsonString());
        }

        // The signed-in user on every request with a valid credential; "system" on the refused one.
        var refused = requestLines.Where(l => l["CorrelationId"]!.GetValue<string>() == RefusedCorrelationId).ToList();
        refused.ShouldNotBeEmpty();
        refused.ShouldAllBe(l => l["UserId"]!.GetValue<string>() == "system");
        requestLines.Except(refused).ShouldAllBe(l => l["UserId"]!.GetValue<string>() == SignedInUser);

        requestLines.ShouldContain(l => l["CorrelationId"]!.GetValue<string>() == "logging-test-1");
        requestLines.ShouldContain(l => l["@l"]!.GetValue<string>() == "Warning");
    }

    [Fact]
    public void Sensitive_values_are_masked_at_the_top_level_and_inside_objects()
    {
        var signIn = _lines.Single(l => l["@m"]!.GetValue<string>().StartsWith("Sign-in by", StringComparison.Ordinal));

        signIn["Email"]!.GetValue<string>().ShouldBe("***");
        signIn["Password"]!.GetValue<string>().ShouldBe("***");
        var attempt = signIn["Attempt"]!;
        attempt["UserName"]!.GetValue<string>().ShouldBe("ann");
        attempt["Password"]!.GetValue<string>().ShouldBe("***");
        attempt["AccessToken"]!.GetValue<string>().ShouldBe("***");
        attempt["Contact"]!["Email"]!.GetValue<string>().ShouldBe("***");
        attempt["Contact"]!["Phone"]!.GetValue<string>().ShouldBe("***");
        _console.ToString().ShouldNotContain("hunter2");
        _console.ToString().ShouldNotContain("ann@example.com");
        _console.ToString().ShouldNotContain("tok-123");
    }

    [Fact]
    public void A_refused_credential_is_logged_once_at_warning_without_the_token_or_its_claims()
    {
        var errors = _factory.Logs.ErrorsFor(RefusedCorrelationId);

        var refusal = errors.ShouldHaveSingleItem();
        refusal.Level.ShouldBe(Serilog.Events.LogEventLevel.Warning);
        refusal.RenderMessage(System.Globalization.CultureInfo.InvariantCulture).ShouldContain("401");

        var output = _console.ToString();
        output.ShouldNotContain(_refusedToken);
        output.ShouldNotContain(_refusedToken.Split('.')[1]);
        output.ShouldNotContain(RefusedUser);
        output.ShouldNotContain(RefusedDisplayName);
        output.ShouldNotContain("IDX10", Case.Sensitive);
        output.ShouldNotContain("signature", Case.Insensitive);
    }

    [Fact]
    public void A_forbidden_request_is_logged_once_at_warning_without_the_token_or_its_claims()
    {
        AssertLoggedOnceWithoutCredential(_factory, ForbiddenCorrelationId, 403, _forbiddenToken, ForbiddenDisplayName, TestTokens.DoorStaff);
    }

    [Fact]
    public void A_rate_limited_request_is_logged_once_at_warning_without_the_token_or_its_claims()
    {
        AssertLoggedOnceWithoutCredential(_limitedFactory, LimitedCorrelationId, 429, _limitedToken, LimitedDisplayName, TestTokens.EventManager);
    }

    [Fact]
    public void Request_and_response_bodies_are_never_logged()
    {
        _console.ToString().ShouldNotContain(BodyMarker);
    }

    [Fact]
    public void Framework_information_events_are_suppressed()
    {
        var frameworkInfo = _lines.Where(l =>
            l["SourceContext"]?.GetValue<string>() is { } source
            && (source.StartsWith("Microsoft.", StringComparison.Ordinal) || source.StartsWith("System.", StringComparison.Ordinal))
            && source != "Microsoft.Hosting.Lifetime"
            && l["@l"]!.GetValue<string>() is "Information" or "Debug" or "Verbose").ToList();

        frameworkInfo.ShouldBeEmpty(string.Join(Environment.NewLine, frameworkInfo.Select(l => l.ToJsonString())));
    }

    private void AssertLoggedOnceWithoutCredential(ApiFactory factory, string correlationId, int status, string token, string displayName, string role)
    {
        var failure = factory.Logs.ErrorsFor(correlationId).ShouldHaveSingleItem();
        failure.Level.ShouldBe(Serilog.Events.LogEventLevel.Warning);
        failure.RenderMessage(CultureInfo.InvariantCulture).ShouldContain(status.ToString(CultureInfo.InvariantCulture));

        _lines.ShouldContain(l => l["CorrelationId"] != null && l["CorrelationId"]!.GetValue<string>() == correlationId);
        var output = _console.ToString();
        output.ShouldNotContain(token);
        output.ShouldNotContain(token.Split('.')[1]);
        output.ShouldNotContain(displayName);
        output.ShouldNotContain(ClaimTenantId.ToString());
        output.ShouldNotContain(role);
    }
}
