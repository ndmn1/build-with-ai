using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Acme.Ticketing.IntegrationTests.Infrastructure;

/// <summary>
/// Shared arrangement for the feature 003 ticket type tests: routes, request bodies built field by field (so a test can
/// leave one out or send a wrong one) and the error shapes of contracts/ticket-types-api.md.
/// </summary>
public abstract class TicketTypeTestBase(ApiFactory factory) : IntegrationTestBase(factory)
{
    protected const string EndedMessage = "The event has ended; its ticket types can't be changed.";

    protected const string DuplicateNameMessage = "This event already has a ticket type with this name.";

    protected static string Route(Guid eventId) => $"/api/v1/events/{eventId}/ticket-types";

    protected static string Route(Guid eventId, Guid id) => $"{Route(eventId)}/{id}";

    /// <summary>A ticket type body; <paramref name="version"/> is sent only when given (update).</summary>
    protected static Dictionary<string, object?> Body(
        string name = "General admission",
        decimal price = 25m,
        string currency = "EUR",
        int quantity = 100,
        DateTimeOffset? salesStartsAt = null,
        DateTimeOffset? salesEndsAt = null,
        string? description = null,
        long? version = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["name"] = name,
            ["description"] = description,
            ["price"] = price,
            ["currency"] = currency,
            ["quantity"] = quantity,
            ["salesStartsAt"] = salesStartsAt,
            ["salesEndsAt"] = salesEndsAt,
        };
        if (version is { } v)
        {
            body["version"] = v;
        }

        return body;
    }

    /// <summary>A venue body for <c>PUT /api/v1/venues/{id}</c> matching what <see cref="TestData.InsertVenueAsync"/> stores.</summary>
    protected static object VenueBody(string name, int capacity, long version) => new
    {
        name,
        addressLine1 = "Main St 1",
        city = "Berlin",
        country = "DE",
        timeZone = "Europe/Berlin",
        capacity,
        version,
    };

    /// <summary>Inserts an event that starts in 20 days and lasts two hours, optionally at a venue.</summary>
    protected Task<Guid> InsertEventAsync(Guid? venueId = null, Guid? tenantId = null, DateTimeOffset? startsAt = null, DateTimeOffset? endsAt = null) =>
        TestData.InsertEventAsync(Factory.ConnectionString, tenantId: tenantId, startsAt: startsAt, endsAt: endsAt, venueId: venueId);

    /// <summary>Inserts an event that started five hours ago and ended an hour ago.</summary>
    protected Task<Guid> InsertEndedEventAsync(Guid? venueId = null) =>
        TestData.InsertEventAsync(
            Factory.ConnectionString,
            startsAt: DateTimeOffset.UtcNow.AddHours(-5),
            endsAt: DateTimeOffset.UtcNow.AddHours(-1),
            venueId: venueId);

    protected Task<Guid> InsertVenueAsync(int capacity = 500, string? name = null, Guid? tenantId = null) =>
        TestData.InsertVenueAsync(Factory.ConnectionString, tenantId: tenantId, name: name ?? $"Venue {Guid.CreateVersion7()}", capacity: capacity);

    protected Task<Guid> InsertTicketTypeAsync(
        Guid eventId,
        string name = "General admission",
        int quantity = 100,
        decimal price = 25.00m,
        string currency = "EUR",
        Guid? tenantId = null,
        DateTimeOffset? salesStartsAt = null,
        Guid? id = null) =>
        TestData.InsertTicketTypeAsync(
            Factory.ConnectionString,
            eventId,
            tenantId: tenantId,
            name: name,
            price: price,
            currency: currency,
            quantity: quantity,
            salesStartsAt: salesStartsAt,
            id: id);

    /// <summary>Creates a ticket type through the API as <see cref="IntegrationTestBase.Client"/> and returns its <c>data</c>.</summary>
    protected async Task<JsonNode> CreateTicketTypeAsync(Guid eventId, Dictionary<string, object?> body)
    {
        var response = await Client.PostAsJsonAsync(Route(eventId), body);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await ReadJsonAsync(response))["data"]!;
    }

    /// <summary>Asserts a 400 whose <c>errors</c> has <paramref name="field"/> and returns that field's first message.</summary>
    protected static async Task<string> FieldErrorAsync(HttpResponseMessage response, string field)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, text);
        var errors = JsonNode.Parse(text)!["errors"]!;
        errors[field].ShouldNotBeNull($"no errors.{field} in {text}");
        return errors[field]![0]!.GetValue<string>();
    }

    /// <summary>Asserts a 409 ProblemDetails and returns its <c>detail</c>.</summary>
    protected static async Task<string> ConflictDetailAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict, text);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        return JsonNode.Parse(text)!["detail"]!.GetValue<string>();
    }

    /// <summary>The JSON text of a number exactly as the API wrote it, for example <c>25.00</c>.</summary>
    protected static string NumberText(JsonNode node) => node.ToJsonString();
}
