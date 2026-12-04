using System.Net;
using Acme.Ticketing.Infrastructure.Payments;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Acme.Ticketing.IntegrationTests.Orders;

/// <summary>FR-306, FR-314, research R54, R59: expiry, the payment grace period and late confirmations (T063).</summary>
public sealed class HoldExpiryTests : IAsyncLifetime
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
    }

    public async ValueTask DisposeAsync()
    {
        _attendee.Dispose();
        _admin.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task After_the_hold_end_the_order_is_expired_and_its_tickets_are_available()
    {
        var (eventId, typeId) = await ArrangeAsync();
        var orderId = await PlaceAsync(eventId, typeId, 4);
        (await AvailableAsync(eventId, typeId)).ShouldBe(6);

        _clock.Advance(TimeSpan.FromMinutes(16));

        (await GetOrderAsync(orderId))["status"]!.GetValue<string>().ShouldBe("expired");
        (await AvailableAsync(eventId, typeId)).ShouldBe(10);
    }

    [Fact]
    public async Task The_first_write_to_an_expired_order_stores_the_expiry_once_with_a_system_record()
    {
        var (eventId, typeId) = await ArrangeAsync();
        var orderId = await PlaceAsync(eventId, typeId, 1);
        _clock.Advance(TimeSpan.FromMinutes(16));

        var response = await Post(PayRoute(orderId), new { paymentToken = "tok_sandbox_success" });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await TestData.ReadAuditRecordsAsync(_factory.ConnectionString, orderId)).Where(a => a.Action == "order.expired").ShouldHaveSingleItem().ActorId.ShouldBe("system");
        (await OrderTestHelpers.ScalarAsync<string>(_factory.ConnectionString, "SELECT status FROM orders WHERE id = @id", orderId)).ShouldBe("expired");
        _factory.Payments.ChargeCalls.ShouldBe(0);
        (await Post(PayRoute(orderId), new { paymentToken = "tok_sandbox_success" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await TestData.ReadAuditRecordsAsync(_factory.ConnectionString, orderId)).Count(a => a.Action == "order.expired").ShouldBe(1);
    }

    [Fact]
    public async Task Us3_5_a_payment_started_before_the_hold_end_and_confirmed_after_it_pays_the_order()
    {
        var (eventId, typeId) = await ArrangeAsync();
        var orderId = await PlaceAsync(eventId, typeId, 2);
        _clock.Advance(TimeSpan.FromMinutes(14));
        _factory.Payments.DuringCharge = _ =>
        {
            _clock.Advance(TimeSpan.FromMinutes(3));
            return Task.CompletedTask;
        };

        var response = await Post(PayRoute(orderId), new { paymentToken = "tok_sandbox_success" });

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var order = await GetOrderAsync(orderId);
        order["status"]!.GetValue<string>().ShouldBe("paid");
        order["tickets"]!.AsArray().Count.ShouldBe(2);
    }

    [Fact]
    public async Task An_unknown_outcome_keeps_the_tickets_held_until_the_grace_end_and_then_the_order_expires()
    {
        var (eventId, typeId) = await ArrangeAsync();
        var orderId = await PlaceAsync(eventId, typeId, 3);
        _factory.Payments.LookupsUnavailable = true;
        (await Post(PayRoute(orderId), new { paymentToken = "tok_sandbox_unavailable" })).StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);

        _clock.Advance(TimeSpan.FromMinutes(20));
        (await GetOrderAsync(orderId))["status"]!.GetValue<string>().ShouldBe("awaitingPayment");
        (await AvailableAsync(eventId, typeId)).ShouldBe(7);

        _clock.Advance(TimeSpan.FromMinutes(6));
        (await GetOrderAsync(orderId))["status"]!.GetValue<string>().ShouldBe("expired");
        (await AvailableAsync(eventId, typeId)).ShouldBe(10);
        _factory.Payments.LookupsUnavailable = false;
    }

    [Fact]
    public async Task A_charge_confirmed_after_the_grace_end_leaves_the_order_expired_and_is_refunded_with_one_system_record()
    {
        var (eventId, typeId) = await ArrangeAsync();
        var orderId = await PlaceAsync(eventId, typeId, 2);
        (await Post(PayRoute(orderId), new { paymentToken = "tok_sandbox_slow" })).StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        _factory.Payments.Charges.ShouldHaveSingleItem();
        _clock.Advance(TimeSpan.FromMinutes(30));

        var order = await GetOrderAsync(orderId);

        order["status"]!.GetValue<string>().ShouldBe("expired");
        order["tickets"]!.AsArray().ShouldBeEmpty();
        _factory.Payments.Refunds.ShouldHaveSingleItem().AmountMinorUnits.ShouldBe(5000);
        var reversed = (await TestData.ReadAuditRecordsAsync(_factory.ConnectionString, orderId)).Where(a => a.Action == "order.charge-reversed").ToList();
        reversed.ShouldHaveSingleItem().ActorId.ShouldBe("system");
        (await GetOrderAsync(orderId))["status"]!.GetValue<string>().ShouldBe("expired");
        (await TestData.ReadAuditRecordsAsync(_factory.ConnectionString, orderId)).Count(a => a.Action == "order.charge-reversed").ShouldBe(1);
        _factory.Payments.Refunds.Count.ShouldBe(1);
    }

    [Fact]
    public async Task An_unavailable_reversal_leaves_no_record_until_a_later_get_completes_it()
    {
        var (eventId, typeId) = await ArrangeAsync();
        var orderId = await PlaceAsync(eventId, typeId, 1);
        (await Post(PayRoute(orderId), new { paymentToken = "tok_sandbox_slow" })).StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        _clock.Advance(TimeSpan.FromMinutes(30));
        _factory.Payments.ScriptRefunds(new SimulatedResponse(SimulatedBehaviour.Unavailable));

        await GetOrderAsync(orderId);
        (await TestData.ReadAuditRecordsAsync(_factory.ConnectionString, orderId)).ShouldNotContain(a => a.Action == "order.charge-reversed");

        await GetOrderAsync(orderId);
        (await TestData.ReadAuditRecordsAsync(_factory.ConnectionString, orderId)).Count(a => a.Action == "order.charge-reversed").ShouldBe(1);
        _factory.Payments.Refunds.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_charge_that_succeeds_after_the_clock_passes_the_grace_end_during_the_call_is_reversed_and_refused()
    {
        var (eventId, typeId) = await ArrangeAsync();
        var orderId = await PlaceAsync(eventId, typeId, 2);
        _factory.Payments.DuringCharge = _ =>
        {
            _clock.Advance(TimeSpan.FromMinutes(40));
            return Task.CompletedTask;
        };

        var response = await Post(PayRoute(orderId), new { paymentToken = "tok_sandbox_success" });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        (await response.Content.ReadAsStringAsync()).ShouldContain("expired before the payment completed");
        var order = await GetOrderAsync(orderId);
        order["status"]!.GetValue<string>().ShouldBe("expired");
        order["tickets"]!.AsArray().ShouldBeEmpty();
        (await AvailableAsync(eventId, typeId)).ShouldBe(10);
        _factory.Payments.Refunds.ShouldHaveSingleItem();
        (await TestData.ReadAuditRecordsAsync(_factory.ConnectionString, orderId)).Count(a => a.Action == "order.charge-reversed").ShouldBe(1);
    }

    [Fact]
    public async Task A_pending_charge_left_by_a_crash_is_resolved_on_the_next_get_once_stale()
    {
        var (eventId, typeId) = await ArrangeAsync();
        var orderId = await OrderTestHelpers.InsertOrderAsync(
            _factory.ConnectionString,
            TestData.OrganizerA,
            eventId,
            "attendee-1",
            "awaiting_payment",
            [new OrderTestHelpers.LineSpec(typeId, 1)],
            holdExpiresAt: _clock.GetUtcNow().AddMinutes(10),
            graceEndsAt: _clock.GetUtcNow().AddMinutes(20),
            placedAt: _clock.GetUtcNow(),
            payments: [new OrderTestHelpers.PaymentSpec(Outcome: "pending", AttemptedAt: _clock.GetUtcNow())]);

        (await GetOrderAsync(orderId))["payment"]!["outcome"]!.GetValue<string>().ShouldBe("pending");

        _clock.Advance(TimeSpan.FromMinutes(2));
        var order = await GetOrderAsync(orderId);

        order["payment"]!["outcome"]!.GetValue<string>().ShouldBe("failed");
        order["status"]!.GetValue<string>().ShouldBe("awaitingPayment");
    }

    private async Task<(Guid EventId, Guid TypeId)> ArrangeAsync()
    {
        var start = _clock.GetUtcNow().AddDays(10);
        var eventId = await TestData.InsertEventAsync(_factory.ConnectionString, startsAt: start);
        return (eventId, await TestData.InsertTicketTypeAsync(_factory.ConnectionString, eventId, quantity: 10));
    }

    private async Task<Guid> PlaceAsync(Guid eventId, Guid typeId, int quantity)
    {
        var response = await Post("/api/v1/me/orders", new
        {
            eventId,
            buyerName = "Ada",
            buyerEmail = "ada@example.com",
            lines = new[] { new { ticketTypeId = typeId, quantity } },
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return System.Text.Json.Nodes.JsonNode.Parse(await response.Content.ReadAsStringAsync())!["data"]!["id"]!.GetValue<Guid>();
    }

    private Task<HttpResponseMessage> Post(string url, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = System.Net.Http.Json.JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return _attendee.SendAsync(request);
    }

    private static string PayRoute(Guid id) => $"/api/v1/me/orders/{id}/pay";

    private async Task<System.Text.Json.Nodes.JsonNode> GetOrderAsync(Guid id)
    {
        var response = await _attendee.GetAsync($"/api/v1/me/orders/{id}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return System.Text.Json.Nodes.JsonNode.Parse(await response.Content.ReadAsStringAsync())!["data"]!;
    }

    private async Task<int> AvailableAsync(Guid eventId, Guid typeId)
    {
        var response = await _admin.GetAsync($"/api/v1/events/{eventId}/ticket-types/{typeId}");
        return System.Text.Json.Nodes.JsonNode.Parse(await response.Content.ReadAsStringAsync())!["data"]!["ticketsAvailable"]!.GetValue<int>();
    }
}
