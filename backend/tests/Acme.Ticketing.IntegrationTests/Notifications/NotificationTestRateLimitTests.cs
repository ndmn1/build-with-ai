using System.Net;
using System.Net.Http.Json;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Notifications;

/// <summary>
/// API-11 (T096): the policy <c>notification-test</c> allows <c>Notifications:TestMessagesPerMinute</c> test messages per user per minute, then
/// 429 with <c>Retry-After</c>; other users and other endpoints are unaffected.
/// </summary>
public sealed class NotificationTestRateLimitTests : IAsyncLifetime
{
    private const int Limit = 2;

    private ApiFactory _factory = null!;

    public async ValueTask InitializeAsync()
    {
        // Notifications stay off: a test message is refused with 422 before it is queued, and the limiter counts it all the same.
        _factory = new ApiFactory(new ApiFactoryOptions
        {
            Settings = new Dictionary<string, string?> { ["Notifications:TestMessagesPerMinute"] = Limit.ToString(System.Globalization.CultureInfo.InvariantCulture) },
        });
        _factory.CreateClient().Dispose();
        await _factory.ResetDatabaseAsync();
    }

    public async ValueTask DisposeAsync() => await _factory.DisposeAsync();

    private static Task<HttpResponseMessage> PostTestAsync(HttpClient client) =>
        client.PostAsJsonAsync("/api/v1/notification-messages", new { channel = "email", to = "ops@organizer.example" });

    [Fact]
    public async Task A_user_over_the_limit_gets_429_with_retry_after_and_other_users_and_endpoints_are_unaffected()
    {
        using var userX = _factory.CreateClient(TestTokens.For("user-x", TestData.OrganizerA, [TestTokens.OrganizerAdmin]));
        using var userY = _factory.CreateClient(TestTokens.For("user-y", TestData.OrganizerA, [TestTokens.OrganizerAdmin]));

        for (var i = 0; i < Limit; i++)
        {
            (await PostTestAsync(userX)).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, $"request {i + 1} reaches the service");
        }

        var refused = await PostTestAsync(userX);

        refused.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        refused.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        refused.Headers.RetryAfter!.Delta!.Value.TotalSeconds.ShouldBeInRange(1, 60);
        (await userX.GetAsync("/api/v1/notification-messages")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await userX.GetAsync("/api/v1/notification-settings")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await PostTestAsync(userY)).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }
}
