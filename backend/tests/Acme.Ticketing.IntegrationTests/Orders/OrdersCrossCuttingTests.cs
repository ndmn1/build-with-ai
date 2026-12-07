using System.Net;
using System.Text.Json.Nodes;
using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Infrastructure.Payments;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Acme.Ticketing.IntegrationTests.Orders;

/// <summary>
/// Cross-cutting checks for feature 004: the purchase rate limit (FR-324, T047, T124), the simulated provider (T066), the
/// sensitive-data scan (SC-304, T115), the audit trail (SC-307, T101) and tenant isolation (SC-305, T100).
/// </summary>
public sealed class OrdersCrossCuttingTests(ApiFactory factory) : OrderTestBase(factory)
{
    [Fact]
    public async Task The_third_place_by_one_attendee_is_429_with_retry_after_while_another_attendee_is_unaffected()
    {
        await using var limited = new ApiFactory(new ApiFactoryOptions { Settings = new Dictionary<string, string?> { ["RateLimiting:Purchase:PermitLimit"] = "2" } });
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        using var first = limited.CreateClient(TestTokens.Attendee(1, TestData.OrganizerA));
        using var second = limited.CreateClient(TestTokens.Attendee(2, TestData.OrganizerA));

        (await PostAsync(first, MyOrders, PlaceBody(eventId, (typeId, 1)))).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await PostAsync(first, MyOrders, PlaceBody(eventId, (typeId, 1)))).StatusCode.ShouldBe(HttpStatusCode.Created);
        var limitedResponse = await PostAsync(first, MyOrders, PlaceBody(eventId, (typeId, 1)), "limited-key");

        var problem = await ProblemAsync(limitedResponse, HttpStatusCode.TooManyRequests);
        problem["status"]!.GetValue<int>().ShouldBe(429);
        limitedResponse.Headers.RetryAfter.ShouldNotBeNull();
        (await PostAsync(second, MyOrders, PlaceBody(eventId, (typeId, 1)))).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await OrderTestHelpers.ScalarAsync<long>(Factory.ConnectionString, "SELECT count(*) FROM idempotency_records WHERE key = 'limited-key'")).ShouldBe(0);
    }

    [Fact]
    public async Task Place_and_pay_share_the_attendees_purchase_budget()
    {
        await using var limited = new ApiFactory(new ApiFactoryOptions { Settings = new Dictionary<string, string?> { ["RateLimiting:Purchase:PermitLimit"] = "2" } });
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        using var attendee = limited.CreateClient(TestTokens.Attendee(1, TestData.OrganizerA));
        var orderId = (await ReadJsonAsync(await PostAsync(attendee, MyOrders, PlaceBody(eventId, (typeId, 1)))))["data"]!["id"]!.GetValue<Guid>();
        (await PostAsync(attendee, PayRoute(orderId), new { paymentToken = SuccessToken })).StatusCode.ShouldBe(HttpStatusCode.OK);

        var third = await PostAsync(attendee, PayRoute(orderId), new { paymentToken = SuccessToken });

        third.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task An_anonymous_place_is_401_not_429_after_another_caller_used_up_the_purchase_limit()
    {
        await using var limited = new ApiFactory(new ApiFactoryOptions { Settings = new Dictionary<string, string?> { ["RateLimiting:Purchase:PermitLimit"] = "1" } });
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        using var attendee = limited.CreateClient(TestTokens.Attendee(1, TestData.OrganizerA));
        using var anonymous = limited.CreateClient();
        await PostAsync(attendee, MyOrders, PlaceBody(eventId, (typeId, 1)));

        (await PostAsync(anonymous, MyOrders, PlaceBody(eventId, (typeId, 1)))).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task The_simulated_provider_repeats_the_original_result_for_the_same_key_and_never_charges_twice()
    {
        var gateway = Factory.Services.GetRequiredService<IPaymentGateway>();
        var orderId = Guid.CreateVersion7();

        var first = await gateway.ChargeAsync(new ChargeRequest("sim-1", 500, "EUR", SimulatedPaymentGateway.SuccessToken, orderId), default);
        var again = await gateway.ChargeAsync(new ChargeRequest("sim-1", 500, "EUR", SimulatedPaymentGateway.InsufficientFundsToken, orderId), default);
        var declined = await gateway.ChargeAsync(new ChargeRequest("sim-2", 500, "EUR", SimulatedPaymentGateway.InsufficientFundsToken, orderId), default);
        var rejected = await gateway.ChargeAsync(new ChargeRequest("sim-3", 500, "EUR", SimulatedPaymentGateway.InvalidToken, orderId), default);

        again.ShouldBe(first);
        declined.Outcome.ShouldBe(GatewayOutcome.Declined);
        declined.Reason.ShouldBe("Insufficient funds.");
        rejected.Outcome.ShouldBe(GatewayOutcome.Rejected);
        (await gateway.GetChargeAsync("sim-1", default)).ShouldBe(first);
        (await gateway.GetChargeAsync("nope", default)).Outcome.ShouldBe(GatewayOutcome.NotFound);
        Factory.Payments.Charges.Select(c => c.ProviderKey).ShouldBe(["sim-1", "sim-2"]);
        await Should.ThrowAsync<PaymentProviderUnavailableException>(() =>
            gateway.ChargeAsync(new ChargeRequest("sim-4", 500, "EUR", SimulatedPaymentGateway.UnavailableToken, orderId), default));
        (await gateway.GetChargeAsync("sim-4", default)).Outcome.ShouldBe(GatewayOutcome.NotFound);
        await Should.ThrowAsync<PaymentProviderUnavailableException>(() =>
            gateway.ChargeAsync(new ChargeRequest("sim-5", 500, "EUR", SimulatedPaymentGateway.SlowToken, orderId), default));
        (await gateway.GetChargeAsync("sim-5", default)).Outcome.ShouldBe(GatewayOutcome.Succeeded);
        var refund = await gateway.RefundAsync(new RefundRequest("rf-1", first.Reference, 500, "EUR", orderId), default);
        (await gateway.RefundAsync(new RefundRequest("rf-1", first.Reference, 500, "EUR", orderId), default)).ShouldBe(refund);
        Factory.Payments.Refunds.ShouldHaveSingleItem();
    }

    /// <summary>T132, FR-316: the slow token really takes time before the call fails, and the charge it created is found by a lookup.</summary>
    [Fact]
    public async Task The_slow_token_waits_for_the_configured_delay_before_the_call_fails()
    {
        var gateway = Factory.Payments;
        var original = gateway.SlowDelay;
        gateway.SlowDelay = TimeSpan.FromMilliseconds(300);
        try
        {
            var started = System.Diagnostics.Stopwatch.StartNew();
            await Should.ThrowAsync<PaymentProviderUnavailableException>(() =>
                gateway.ChargeAsync(new ChargeRequest("slow-1", 500, "EUR", SimulatedPaymentGateway.SlowToken, Guid.CreateVersion7()), default));
            started.Stop();

            started.Elapsed.ShouldBeGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(280));
            (await gateway.GetChargeAsync("slow-1", default)).Outcome.ShouldBe(GatewayOutcome.Succeeded);
        }
        finally
        {
            gateway.SlowDelay = original;
        }
    }

    [Fact]
    public async Task A_caller_that_gives_up_stops_the_slow_wait()
    {
        var gateway = new SimulatedPaymentGateway(Options.Create(new PaymentsOptions { SimulatedSlowDelayMilliseconds = 60_000 }));
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Should.ThrowAsync<OperationCanceledException>(() =>
            gateway.ChargeAsync(new ChargeRequest("slow-2", 500, "EUR", SimulatedPaymentGateway.SlowToken, Guid.CreateVersion7()), cancel.Token));
    }

    [Theory]
    [InlineData(null, 11_000)]
    [InlineData(0, 0)]
    [InlineData(250, 250)]
    public void The_slow_delay_defaults_to_the_provider_timeout_plus_one_second(int? configured, int expectedMilliseconds)
    {
        var gateway = new SimulatedPaymentGateway(Options.Create(new PaymentsOptions { TimeoutSeconds = 10, SimulatedSlowDelayMilliseconds = configured }));

        gateway.SlowDelay.ShouldBe(TimeSpan.FromMilliseconds(expectedMilliseconds));
    }

    [Fact]
    public async Task Sc_304_no_table_or_log_holds_a_payment_token_or_the_buyer_email_in_logs()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var attendee = Attendee();
        var tokens = new[] { SuccessToken, "tok_sandbox_decline_insufficient_funds", "tok_sandbox_invalid", "tok_sandbox_slow", "tok_sandbox_unavailable" };
        foreach (var token in tokens)
        {
            var orderId = (await PlaceAsync(attendee, eventId, (typeId, 1)))["id"]!.GetValue<Guid>();
            await PostAsync(attendee, PayRoute(orderId), new { paymentToken = token });
            await attendee.GetAsync(MyOrder(orderId));
        }

        var paid = (await PlaceAsync(attendee, eventId, (typeId, 1)))["id"]!.GetValue<Guid>();
        await PayAsync(attendee, paid, key: "scan-pay");
        await PostAsync(Client, RefundRoute(paid), null);
        var cancelled = (await PlaceAsync(attendee, eventId, (typeId, 1)))["id"]!.GetValue<Guid>();
        await attendee.PostAsync(CancelRoute(cancelled), null);

        await using var connection = new NpgsqlConnection(Factory.ConnectionString);
        await connection.OpenAsync();
        var tableNames = new List<string>();
        await using (var tables = new NpgsqlCommand("SELECT table_name FROM information_schema.tables WHERE table_schema = 'public' AND table_type = 'BASE TABLE' AND table_name <> '__EFMigrationsHistory'", connection))
        await using (var reader = await tables.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                tableNames.Add(reader.GetString(0));
            }
        }

        foreach (var table in tableNames.Where(t => t is not ("orders" or "idempotency_records")))
        {
            var row = await OrderTestHelpers.ScalarAsync<string>(Factory.ConnectionString, $"SELECT coalesce(string_agg(t::text, ' '), '') FROM {table} t");
            foreach (var token in tokens)
            {
                row.ShouldNotContain(token, customMessage: $"table {table} holds a payment token");
            }

            row.ShouldNotContain("ada@example.com", customMessage: $"table {table} holds a buyer email");
        }

        foreach (var table in new[] { "orders", "idempotency_records" })
        {
            var row = await OrderTestHelpers.ScalarAsync<string>(Factory.ConnectionString, $"SELECT coalesce(string_agg(t::text, ' '), '') FROM {table} t");
            tokens.ShouldAllBe(token => !row.Contains(token, StringComparison.Ordinal), $"table {table} holds a payment token");
        }

        var logs = string.Join('\n', Factory.Logs.Events.Select(e => e.RenderMessage() + string.Join(' ', e.Properties.Select(p => p.Value.ToString()))));
        tokens.ShouldAllBe(token => !logs.Contains(token, StringComparison.Ordinal));
        logs.ShouldNotContain("ada@example.com");
    }

    /// <summary>T128, SC-309: from a ticket type to valid tickets takes 2 requests, and 1 for an order with a total of 0.</summary>
    [Fact]
    public async Task Sc_309_an_attendee_holds_valid_tickets_after_two_requests_and_after_one_for_a_free_order()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var free = await InsertTicketTypeAsync(eventId, price: 0m, name: "Free entry");
        var attendee = Attendee();
        var requests = 0;

        async Task<JsonNode> CallAsync(string url, object body, HttpStatusCode expected)
        {
            requests++;
            var response = await PostAsync(attendee, url, body);
            response.StatusCode.ShouldBe(expected, await response.Content.ReadAsStringAsync());
            return (await ReadJsonAsync(response))["data"]!;
        }

        var placed = await CallAsync(MyOrders, PlaceBody(eventId, (typeId, 2)), HttpStatusCode.Created);
        placed["status"]!.GetValue<string>().ShouldBe("awaitingPayment");
        var paid = await CallAsync(PayRoute(placed["id"]!.GetValue<Guid>()), new { paymentToken = SuccessToken }, HttpStatusCode.OK);

        requests.ShouldBe(2);
        paid["status"]!.GetValue<string>().ShouldBe("paid");
        paid["tickets"]!.AsArray().Count.ShouldBe(2);
        paid["tickets"]!.AsArray().ShouldAllBe(t => t!["status"]!.GetValue<string>() == "valid" && !string.IsNullOrEmpty(t["code"]!.GetValue<string>()));

        requests = 0;
        var freeOrder = await CallAsync(MyOrders, PlaceBody(eventId, (free, 2)), HttpStatusCode.Created);

        requests.ShouldBe(1);
        freeOrder["status"]!.GetValue<string>().ShouldBe("paid");
        freeOrder["tickets"]!.AsArray().Count.ShouldBe(2);
        freeOrder["tickets"]!.AsArray().ShouldAllBe(t => t!["status"]!.GetValue<string>() == "valid");
    }

    /// <summary>T130, FR-315, SC-304: card numbers, security codes and expiry dates sent by a client are stored nowhere and logged nowhere.</summary>
    [Fact]
    public async Task Sc_304_card_details_sent_in_a_request_are_stored_and_logged_nowhere()
    {
        const string CardNumber = "4111111111111111";
        const string SecurityCode = "73719";
        const string Expiry = "11/2037";
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var attendee = Attendee();
        var placeBody = PlaceBody(eventId, (typeId, 1));
        placeBody["cardNumber"] = CardNumber;
        placeBody["securityCode"] = SecurityCode;
        placeBody["expiry"] = Expiry;
        await PostAsync(attendee, MyOrders, placeBody);
        var orderId = (await PlaceAsync(attendee, eventId, (typeId, 1)))["id"]!.GetValue<Guid>();

        await PostAsync(attendee, PayRoute(orderId), new { paymentToken = SuccessToken, cardNumber = CardNumber, cvc = SecurityCode, expiry = Expiry });
        await PostAsync(attendee, PayRoute(orderId), new { paymentToken = CardNumber, cvc = SecurityCode, expiry = Expiry });
        await PostAsync(attendee, PayRoute(orderId), new { paymentToken = SuccessToken, card = new { number = CardNumber, cvc = SecurityCode, expiry = Expiry } });

        await using var connection = new NpgsqlConnection(Factory.ConnectionString);
        await connection.OpenAsync();
        var tableNames = new List<string>();
        await using (var tables = new NpgsqlCommand("SELECT table_name FROM information_schema.tables WHERE table_schema = 'public' AND table_type = 'BASE TABLE' AND table_name <> '__EFMigrationsHistory'", connection))
        await using (var reader = await tables.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                tableNames.Add(reader.GetString(0));
            }
        }

        foreach (var table in tableNames)
        {
            var rows = await OrderTestHelpers.ScalarAsync<string>(Factory.ConnectionString, $"SELECT coalesce(string_agg(t::text, ' '), '') FROM {table} t");
            foreach (var marker in new[] { CardNumber, SecurityCode, Expiry })
            {
                rows.ShouldNotContain(marker, customMessage: $"table {table} holds card data");
            }
        }

        var logs = string.Join('\n', Factory.Logs.Events.Select(e => e.RenderMessage() + string.Join(' ', e.Properties.Select(p => p.Value.ToString()))));
        foreach (var marker in new[] { CardNumber, SecurityCode, Expiry })
        {
            logs.ShouldNotContain(marker);
        }
    }

    [Fact]
    public async Task Sc_307_each_order_action_writes_exactly_one_record_and_none_holds_buyer_data()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var attendee = Attendee();
        var orderId = (await PlaceAsync(attendee, eventId, (typeId, 1)))["id"]!.GetValue<Guid>();
        await PostAsync(attendee, PayRoute(orderId), new { paymentToken = "tok_sandbox_decline_card_declined" });
        await PostAsync(attendee, PayRoute(orderId), new { paymentToken = "tok_sandbox_invalid" });
        await PayAsync(attendee, orderId);
        await PostAsync(Client, RefundRoute(orderId), null);
        await PostAsync(Client, RefundRoute(orderId), null);

        var records = await TestData.ReadAuditRecordsAsync(Factory.ConnectionString, orderId);

        records.Select(r => r.Action).ShouldBe(["order.placed", "order.paid", "order.refunded"], ignoreOrder: true);
        records.ShouldAllBe(r => r.ItemType == "order");
        var everything = string.Join(' ', records.Select(r => string.Join(' ', r.Changes.Select(c => c.NewValue + c.OldValue))));
        // Guids and sandbox charge ids are hex, so one can spell "ada" by chance; the names are looked for outside the identifiers.
        System.Text.RegularExpressions.Regex.Replace(everything, "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}|ch_sbx_[0-9a-fA-F]+", string.Empty).ShouldNotContain("Ada");
        everything.ShouldNotContain("example.com");
        everything.ShouldNotContain("tok_");
        var list = await ReadJsonAsync(await Client.GetAsync($"/api/v1/audit-records?itemType=order&itemId={orderId}"));
        list["meta"]!["totalCount"]!.GetValue<int>().ShouldBe(3);
    }

    [Fact]
    public async Task Sc_305_no_order_is_visible_countable_or_changeable_across_organizers_or_attendees()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var orderA = (await PlaceAsync(Attendee(1), eventId, (typeId, 3)))["id"]!.GetValue<Guid>();
        var adminB = ClientFor("bob", TestData.OrganizerB, [TestTokens.OrganizerAdmin]);
        var eventB = await InsertEventAsync(tenantId: TestData.OrganizerB);
        var typeB = await InsertTicketTypeAsync(eventB, tenantId: TestData.OrganizerB);

        var listB = await ReadJsonAsync(await adminB.GetAsync(AdminOrders));
        var typesB = await ReadJsonAsync(await adminB.GetAsync($"/api/v1/events/{eventB}/ticket-types"));

        listB["meta"]!["totalCount"]!.GetValue<int>().ShouldBe(0);
        typesB["data"]![0]!["ticketsHeld"]!.GetValue<int>().ShouldBe(0);
        typesB["data"]![0]!["id"]!.GetValue<Guid>().ShouldBe(typeB);
        (await adminB.GetAsync(AdminOrder(orderA))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PostAsync(adminB, RefundRoute(orderA), null)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Attendee(1, TestData.OrganizerB).PostAsync(CancelRoute(orderA), null)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PostAsync(Attendee(1, TestData.OrganizerB), PayRoute(orderA), new { paymentToken = SuccessToken })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PostAsync(Attendee(1, TestData.OrganizerB), MyOrders, PlaceBody(eventId, (typeId, 1)))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await OrderTestHelpers.ScalarAsync<string>(Factory.ConnectionString, "SELECT status FROM orders WHERE id = @id", orderA)).ShouldBe("awaiting_payment");
    }

    [Fact]
    public async Task An_attendee_of_a_suspended_organizer_is_forbidden()
    {
        await TestData.InsertSuspendedOrganizerCAsync(Factory.ConnectionString);

        var response = await Attendee(1, TestData.OrganizerC).GetAsync(MyOrders);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }
}
