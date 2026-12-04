using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Acme.Ticketing.IntegrationTests.Orders;

/// <summary>
/// SC-307, FR-325 (T125): one run places, pays, cancels, expires, refunds and places a free order, then checks that every
/// order has exactly one audit record per action, each with its amount and currency, the right actor and no buyer data.
/// It checks the status of every step, so a failing run says which request went wrong.
/// </summary>
public sealed class OrderAuditCompletenessTests : IAsyncLifetime
{
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private ApiFactory _factory = null!;
    private HttpClient _attendee = null!;
    private HttpClient _admin = null!;

    public async ValueTask InitializeAsync()
    {
        _factory = new ApiFactory(new ApiFactoryOptions { ConfigureServices = s => s.AddSingleton<TimeProvider>(_clock) });
        _attendee = _factory.CreateClient(TestTokens.Attendee(1, TestData.OrganizerA));
        _admin = _factory.CreateClient(TestTokens.DefaultAdmin());
        await _factory.ResetDatabaseAsync();
        _factory.Logs.Clear();
    }

    public async ValueTask DisposeAsync()
    {
        _attendee.Dispose();
        _admin.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task Sc_307_every_order_has_exactly_one_matching_record_per_action_with_amount_currency_and_actor()
    {
        var eventId = await TestData.InsertEventAsync(_factory.ConnectionString, startsAt: _clock.GetUtcNow().AddDays(10));
        var paidType = await TestData.InsertTicketTypeAsync(_factory.ConnectionString, eventId, quantity: 50, price: 25.00m);
        var freeType = await TestData.InsertTicketTypeAsync(_factory.ConnectionString, eventId, quantity: 50, price: 0m, name: "Free entry");

        var refunded = await PlaceAsync(paidType, 2);
        await PayAsync(refunded, "tok_sandbox_decline_card_declined", HttpStatusCode.PaymentRequired);
        await PayAsync(refunded, "tok_sandbox_invalid", HttpStatusCode.BadRequest);
        await PayAsync(refunded, "tok_sandbox_success", HttpStatusCode.OK);
        (await PostAsync(_admin, $"/api/v1/orders/{refunded}/refund", null)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await PostAsync(_admin, $"/api/v1/orders/{refunded}/refund", null)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var cancelled = await PlaceAsync(paidType, 1);
        (await _attendee.PostAsync($"/api/v1/me/orders/{cancelled}/cancel", null)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await _attendee.PostAsync($"/api/v1/me/orders/{cancelled}/cancel", null)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var expired = await PlaceAsync(paidType, 3);
        _clock.Advance(TimeSpan.FromMinutes(16));
        await PayAsync(expired, "tok_sandbox_success", HttpStatusCode.BadRequest);
        await PayAsync(expired, "tok_sandbox_success", HttpStatusCode.BadRequest);
        (await _attendee.GetAsync($"/api/v1/me/orders/{expired}")).StatusCode.ShouldBe(HttpStatusCode.OK);

        var free = await PlaceAsync(freeType, 2);

        await AssertRecordsAsync(refunded, ["order.placed", "order.paid", "order.refunded"], 50m, "EUR", ["attendee-1", "attendee-1", "test-admin"]);
        await AssertRecordsAsync(cancelled, ["order.placed", "order.cancelled"], 25m, "EUR", ["attendee-1", "attendee-1"]);
        await AssertRecordsAsync(expired, ["order.placed", "order.expired"], 75m, "EUR", ["attendee-1", "system"]);
        await AssertRecordsAsync(free, ["order.placed", "order.paid"], 0m, "EUR", ["attendee-1", "attendee-1"]);
        (await OrderTestHelpers.ScalarAsync<long>(_factory.ConnectionString, "SELECT count(*) FROM audit_records WHERE item_type = 'order'")).ShouldBe(9);
    }

    private async Task AssertRecordsAsync(Guid orderId, string[] actions, decimal amount, string currency, string[] actors)
    {
        var records = await TestData.ReadAuditRecordsAsync(_factory.ConnectionString, orderId);

        records.Select(r => r.Action).ShouldBe(actions, ignoreOrder: true, customMessage: $"order {orderId}");
        records.ShouldAllBe(r => r.ItemType == "order" && !string.IsNullOrEmpty(r.CorrelationId));
        foreach (var (record, index) in actions.Select((action, i) => (records.Single(r => r.Action == action), i)))
        {
            record.ActorId.ShouldBe(actors[index], $"{record.Action} of order {orderId}");
            var changes = record.Changes.ToDictionary(c => c.Field, c => c.NewValue);
            var recorded = changes.TryGetValue("amount", out var a) ? a : changes.GetValueOrDefault("total");
            recorded.ShouldNotBeNull($"{record.Action} has no amount");
            decimal.Parse(recorded, CultureInfo.InvariantCulture).ShouldBe(amount, $"{record.Action} amount");
            changes["currency"].ShouldBe(currency, $"{record.Action} currency");
            string.Join(' ', record.Changes.Select(c => c.NewValue + c.OldValue)).ShouldNotContain("example.com");
        }
    }

    private async Task<Guid> PlaceAsync(Guid typeId, int quantity)
    {
        var eventId = await OrderTestHelpers.ScalarAsync<Guid>(_factory.ConnectionString, "SELECT event_id FROM ticket_types WHERE id = @id", typeId);
        var response = await PostAsync(_attendee, "/api/v1/me/orders", new
        {
            eventId,
            buyerName = "Ada",
            buyerEmail = "ada@example.com",
            lines = new[] { new { ticketTypeId = typeId, quantity } },
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!["data"]!["id"]!.GetValue<Guid>();
    }

    private async Task PayAsync(Guid orderId, string token, HttpStatusCode expected)
    {
        var response = await PostAsync(_attendee, $"/api/v1/me/orders/{orderId}/pay", new { paymentToken = token });
        response.StatusCode.ShouldBe(expected, await response.Content.ReadAsStringAsync());
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string url, object? body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return client.SendAsync(request);
    }
}
