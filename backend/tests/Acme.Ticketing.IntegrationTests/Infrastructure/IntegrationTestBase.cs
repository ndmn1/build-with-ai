using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Acme.Ticketing.IntegrationTests.Infrastructure;

/// <summary>
/// Starts each test with an empty database (organizers A and B only), no captured logs and fresh clients.
/// <see cref="Client"/> is an <c>organizer-admin</c> of organizer A (research R36).
/// </summary>
public abstract class IntegrationTestBase(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    public const string DefaultUserId = "test-admin";

    public const string DefaultDisplayName = "Test Admin";

    private readonly List<HttpClient> _clients = [];

    protected ApiFactory Factory { get; } = factory;

    /// <summary>Signed in as <see cref="DefaultUserId"/>, <c>organizer-admin</c> of organizer A.</summary>
    protected HttpClient Client { get; private set; } = null!;

    /// <summary>Sends no credential.</summary>
    protected HttpClient AnonymousClient { get; private set; } = null!;

    public virtual async ValueTask InitializeAsync()
    {
        // Creating the client starts the host (and its dev seeder) before the reset empties the tables.
        Client = ClientWithToken(TestTokens.For(DefaultUserId, ApiFactory.DefaultTenantId, [TestTokens.OrganizerAdmin], DefaultDisplayName));
        AnonymousClient = ClientWithToken(null);
        await Factory.ResetDatabaseAsync();
        Factory.Logs.Clear();
    }

    public virtual ValueTask DisposeAsync()
    {
        foreach (var client in _clients)
        {
            client.Dispose();
        }

        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }

    /// <summary>A client signed in as <paramref name="userId"/> of <paramref name="tenantId"/> with <paramref name="roles"/>.</summary>
    protected HttpClient ClientFor(string userId, Guid tenantId, IEnumerable<string> roles, string? displayName = null) =>
        ClientWithToken(TestTokens.For(userId, tenantId, roles, displayName));

    /// <summary>A client that sends <paramref name="token"/> as is, or no credential when it is null.</summary>
    protected HttpClient ClientWithToken(string? token)
    {
        var client = Factory.CreateClient(token);
        _clients.Add(client);
        return client;
    }

    protected static async Task<JsonNode> ReadJsonAsync(HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync())
        ?? throw new InvalidOperationException("Empty response body.");

    protected static string CorrelationIdOf(HttpResponseMessage response) =>
        response.Headers.GetValues("X-Correlation-ID").Single();

    protected async Task<JsonNode> CreateEventAsync(
        string title = "Spring Jazz Night",
        DateTimeOffset? startsAt = null,
        DateTimeOffset? endsAt = null,
        string? description = "An evening of live jazz.")
    {
        var start = startsAt ?? DateTimeOffset.UtcNow.AddDays(30);
        var response = await Client.PostAsJsonAsync("/api/v1/events", new
        {
            title,
            description,
            startsAt = start,
            endsAt = endsAt ?? start.AddHours(3),
        });
        response.EnsureSuccessStatusCode();
        return (await ReadJsonAsync(response))["data"]!;
    }

    protected static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web);
}
