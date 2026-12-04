using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Acme.Ticketing.IntegrationTests.Infrastructure;

/// <summary>
/// Shared arrangement for the feature 004 order tests: routes, attendee clients, request bodies with an
/// <c>Idempotency-Key</c>, and the error shapes of contracts/my-orders-api.md and orders-api.md.
/// </summary>
public abstract class OrderTestBase(ApiFactory factory) : IntegrationTestBase(factory)
{
    protected const string MyOrders = "/api/v1/me/orders";

    protected const string AdminOrders = "/api/v1/orders";

    protected const string SuccessToken = "tok_sandbox_success";

    protected static string MyOrder(Guid orderId) => $"{MyOrders}/{orderId}";

    protected static string PayRoute(Guid orderId) => $"{MyOrders}/{orderId}/pay";

    protected static string CancelRoute(Guid orderId) => $"{MyOrders}/{orderId}/cancel";

    protected static string AdminOrder(Guid orderId) => $"{AdminOrders}/{orderId}";

    protected static string RefundRoute(Guid orderId) => $"{AdminOrders}/{orderId}/refund";

    /// <summary>Attendee <c>attendee-&lt;n&gt;</c> of <paramref name="tenantId"/> (organizer A by default).</summary>
    protected HttpClient Attendee(int n = 1, Guid? tenantId = null) => ClientWithToken(TestTokens.Attendee(n, tenantId ?? TestData.OrganizerA));

    protected Task<Guid> InsertEventAsync(Guid? tenantId = null, DateTimeOffset? startsAt = null, DateTimeOffset? endsAt = null, bool isDeleted = false, string title = "Spring Concert") =>
        TestData.InsertEventAsync(Factory.ConnectionString, tenantId: tenantId, title: title, startsAt: startsAt, endsAt: endsAt, isDeleted: isDeleted);

    protected Task<Guid> InsertTicketTypeAsync(
        Guid eventId,
        int quantity = 100,
        decimal price = 25.00m,
        string name = "General admission",
        Guid? tenantId = null,
        DateTimeOffset? salesStartsAt = null,
        DateTimeOffset? salesEndsAt = null,
        string currency = "EUR") =>
        TestData.InsertTicketTypeAsync(
            Factory.ConnectionString,
            eventId,
            tenantId: tenantId,
            name: name,
            price: price,
            currency: currency,
            quantity: quantity,
            salesStartsAt: salesStartsAt,
            salesEndsAt: salesEndsAt);

    /// <summary>An event of organizer A with one ticket type; returns both IDs.</summary>
    protected async Task<(Guid EventId, Guid TicketTypeId)> ArrangeOnSaleAsync(int quantity = 100, decimal price = 25.00m)
    {
        var eventId = await InsertEventAsync();
        return (eventId, await InsertTicketTypeAsync(eventId, quantity: quantity, price: price));
    }

    protected static Dictionary<string, object?> PlaceBody(Guid eventId, params (Guid TicketTypeId, int Quantity)[] lines) => new()
    {
        ["eventId"] = eventId,
        ["buyerName"] = "Ada Attendee",
        ["buyerEmail"] = "ada@example.com",
        ["lines"] = lines.Select(l => new Dictionary<string, object?> { ["ticketTypeId"] = l.TicketTypeId, ["quantity"] = l.Quantity }).ToList(),
    };

    /// <summary>POSTs <paramref name="body"/> as JSON with <paramref name="key"/> (a new one when null) as the <c>Idempotency-Key</c>.</summary>
    protected static Task<HttpResponseMessage> PostAsync(HttpClient client, string url, object? body, string? key = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
        return client.SendAsync(request);
    }

    /// <summary>Places an order and asserts 201; returns its <c>data</c>.</summary>
    protected async Task<JsonNode> PlaceAsync(HttpClient client, Guid eventId, params (Guid TicketTypeId, int Quantity)[] lines)
    {
        var response = await PostAsync(client, MyOrders, PlaceBody(eventId, lines));
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await ReadJsonAsync(response))["data"]!;
    }

    /// <summary>Pays an order and asserts 200; returns its <c>data</c>.</summary>
    protected async Task<JsonNode> PayAsync(HttpClient client, Guid orderId, string token = SuccessToken, string? key = null)
    {
        var response = await PostAsync(client, PayRoute(orderId), new { paymentToken = token }, key);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await ReadJsonAsync(response))["data"]!;
    }

    /// <summary>The ticket type as organizer A's administrator sees it, with its sold, held and available counts.</summary>
    protected async Task<JsonNode> TicketTypeAsync(Guid eventId, Guid ticketTypeId)
    {
        var response = await Client.GetAsync($"/api/v1/events/{eventId}/ticket-types/{ticketTypeId}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await ReadJsonAsync(response))["data"]!;
    }

    protected async Task<int> AvailableAsync(Guid eventId, Guid ticketTypeId) =>
        (await TicketTypeAsync(eventId, ticketTypeId))["ticketsAvailable"]!.GetValue<int>();

    protected Task<long> CountAsync(string table) =>
        OrderTestHelpers.ScalarAsync<long>(Factory.ConnectionString, $"SELECT count(*) FROM {table}");

    /// <summary>Asserts a 400 whose <c>errors</c> has <paramref name="field"/> and returns that field's first message.</summary>
    protected static async Task<string> FieldErrorAsync(HttpResponseMessage response, string field)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, text);
        var errors = JsonNode.Parse(text)?["errors"];
        errors.ShouldNotBeNull($"no errors in {text}");
        errors[field].ShouldNotBeNull($"no errors.{field} in {text}");
        return errors[field]![0]!.GetValue<string>();
    }

    /// <summary>Asserts <paramref name="status"/> with a ProblemDetails body and returns it.</summary>
    protected static async Task<JsonNode> ProblemAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(status, text);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        return JsonNode.Parse(text)!;
    }

    /// <summary>The JSON text of a number exactly as the API wrote it, for example <c>75.00</c>.</summary>
    protected static string NumberText(JsonNode node) => node.ToJsonString();
}
