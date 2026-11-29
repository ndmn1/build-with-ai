using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Acme.Ticketing.IntegrationTests.Infrastructure;

/// <summary>Starts each test with an empty database, no captured logs and a fresh client.</summary>
public abstract class IntegrationTestBase(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    protected ApiFactory Factory { get; } = factory;

    protected HttpClient Client { get; private set; } = null!;

    public virtual async ValueTask InitializeAsync()
    {
        // Creating the client starts the host (and its dev seeder) before the reset empties the tables.
        Client = Factory.CreateClient();
        await Factory.ResetDatabaseAsync();
        Factory.Logs.Clear();
    }

    public virtual ValueTask DisposeAsync()
    {
        Client.Dispose();
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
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
