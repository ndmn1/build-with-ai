using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Security;

/// <summary>
/// US5 (FR-119–FR-121, FR-125, SC-105): fixed-window limits per signed-in user and, for anonymous or rejected
/// credentials, per network address; 429 ProblemDetails with Retry-After; health is never limited.
/// </summary>
public sealed class RateLimitingTests : IAsyncLifetime
{
    private const int UserLimit = 3;
    private const int AnonymousLimit = 2;
    private const int WindowSeconds = 60;

    private ApiFactory _factory = null!;

    public async ValueTask InitializeAsync()
    {
        _factory = new ApiFactory(new ApiFactoryOptions
        {
            Settings = new Dictionary<string, string?>
            {
                ["RateLimiting:Authenticated:PermitLimit"] = UserLimit.ToString(CultureInfo.InvariantCulture),
                ["RateLimiting:Authenticated:WindowSeconds"] = WindowSeconds.ToString(CultureInfo.InvariantCulture),
                ["RateLimiting:Anonymous:PermitLimit"] = AnonymousLimit.ToString(CultureInfo.InvariantCulture),
                ["RateLimiting:Anonymous:WindowSeconds"] = WindowSeconds.ToString(CultureInfo.InvariantCulture),
            },
        });
        _factory.CreateClient().Dispose();
        await _factory.ResetDatabaseAsync();
    }

    public async ValueTask DisposeAsync() => await _factory.DisposeAsync();

    [Fact]
    public async Task A_user_over_the_limit_gets_429_with_retry_after_and_problem_details()
    {
        using var userX = Client("user-x", TestData.OrganizerA);

        for (var i = 0; i < UserLimit; i++)
        {
            (await userX.GetAsync("/api/v1/events")).StatusCode.ShouldBe(HttpStatusCode.OK, $"request {i + 1}");
        }

        var refused = await userX.GetAsync("/api/v1/events");

        refused.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        refused.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        refused.Headers.CacheControl!.NoStore.ShouldBeTrue();
        var retryAfter = refused.Headers.RetryAfter!.Delta!.Value.TotalSeconds;
        retryAfter.ShouldBeInRange(1, WindowSeconds);
        var problem = await ReadAsync(refused);
        problem["status"]!.GetValue<int>().ShouldBe(429);
        problem["title"]!.GetValue<string>().ShouldBe("Too many requests");
        problem["detail"]!.GetValue<string>().ShouldBe($"Rate limit exceeded. Retry after {retryAfter:0} seconds.");
        problem["traceId"]!.GetValue<string>().ShouldNotBeNullOrWhiteSpace();
        problem["correlationId"]!.GetValue<string>().ShouldBe(refused.Headers.GetValues("X-Correlation-ID").Single());
    }

    [Fact]
    public async Task Other_users_of_the_same_and_another_organizer_are_unaffected()
    {
        using var userX = Client("user-x", TestData.OrganizerA);
        using var userY = Client("user-y", TestData.OrganizerA);
        using var userZ = Client("user-z", TestData.OrganizerB);
        for (var i = 0; i <= UserLimit; i++)
        {
            await userX.GetAsync("/api/v1/events");
        }

        (await userX.GetAsync("/api/v1/events")).StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        (await userY.GetAsync("/api/v1/events")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await userZ.GetAsync("/api/v1/events")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Anonymous_and_rejected_credentials_from_one_address_share_its_limit_and_get_429_not_401()
    {
        using var anonymous = _factory.CreateClient();
        using var rejected = _factory.CreateClient(TestTokens.WronglySigned());
        using var elsewhere = _factory.CreateClient();

        (await SendFromAsync(anonymous, "10.1.0.1")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await SendFromAsync(rejected, "10.1.0.1")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        (await SendFromAsync(anonymous, "10.1.0.1")).StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        var refusedToken = await SendFromAsync(rejected, "10.1.0.1");
        refusedToken.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        refusedToken.Headers.RetryAfter.ShouldNotBeNull();

        (await SendFromAsync(elsewhere, "10.1.0.2")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_valid_credential_is_counted_per_user_not_per_address()
    {
        using var userX = Client("user-x", TestData.OrganizerA);
        using var anonymous = _factory.CreateClient();
        for (var i = 0; i < AnonymousLimit; i++)
        {
            await SendFromAsync(anonymous, "10.2.0.1");
        }

        (await SendFromAsync(anonymous, "10.2.0.1")).StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        (await SendFromAsync(userX, "10.2.0.1")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    public async Task Health_endpoints_are_never_limited(string path)
    {
        using var anonymous = _factory.CreateClient();
        using var userX = Client("user-x", TestData.OrganizerA);
        for (var i = 0; i <= UserLimit; i++)
        {
            await SendFromAsync(anonymous, "10.3.0.1");
            await userX.GetAsync("/api/v1/events");
        }

        for (var i = 0; i < UserLimit * 3; i++)
        {
            (await SendFromAsync(anonymous, "10.3.0.1", path)).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await userX.GetAsync(path)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task A_refused_write_creates_no_event_and_no_audit_record()
    {
        using var userX = Client("user-x", TestData.OrganizerA);
        for (var i = 0; i < UserLimit; i++)
        {
            await userX.GetAsync("/api/v1/events");
        }

        var start = DateTimeOffset.UtcNow.AddDays(10);
        var refused = await userX.PostAsJsonAsync("/api/v1/events", new { title = "Over the limit", startsAt = start, endsAt = start.AddHours(1) });

        refused.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        (await TestData.CountEventsAsync(_factory.ConnectionString)).ShouldBe(0);
        (await TestData.CountAuditRecordsAsync(_factory.ConnectionString)).ShouldBe(0);
    }

    private HttpClient Client(string userId, Guid organizer) =>
        _factory.CreateClient(TestTokens.For(userId, organizer, [TestTokens.OrganizerAdmin]));

    private static async Task<HttpResponseMessage> SendFromAsync(HttpClient client, string address, string path = "/api/v1/events")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add(ApiFactory.TestRemoteIpHeader, address);
        return await client.SendAsync(request);
    }

    private static async Task<System.Text.Json.Nodes.JsonNode> ReadAsync(HttpResponseMessage response) =>
        System.Text.Json.Nodes.JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
}
