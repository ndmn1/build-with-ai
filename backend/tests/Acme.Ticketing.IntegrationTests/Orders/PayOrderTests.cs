using System.Net;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Orders;

/// <summary>US3, contracts/my-orders-api.md "Pay" and "Cancel" (T061, T062, T064).</summary>
public sealed class PayOrderTests(ApiFactory factory) : OrderTestBase(factory)
{
    [Fact]
    public async Task Us3_1_a_successful_payment_pays_the_order_and_issues_one_ticket_per_admission()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync(quantity: 100, price: 25.00m);
        var attendee = Attendee();
        var orderId = (await PlaceAsync(attendee, eventId, (typeId, 3)))["id"]!.GetValue<Guid>();

        var order = await PayAsync(attendee, orderId);

        order["status"]!.GetValue<string>().ShouldBe("paid");
        order["paidAt"].ShouldNotBeNull();
        order["tickets"]!.AsArray().Count.ShouldBe(3);
        order["payment"]!["outcome"]!.GetValue<string>().ShouldBe("succeeded");
        var charge = Factory.Payments.Charges.ShouldHaveSingleItem();
        charge.AmountMinorUnits.ShouldBe(7500);
        charge.Currency.ShouldBe("EUR");
        charge.OrderId.ShouldBe(orderId);
        var ticketType = await TicketTypeAsync(eventId, typeId);
        ticketType["ticketsSold"]!.GetValue<int>().ShouldBe(3);
        ticketType["ticketsHeld"]!.GetValue<int>().ShouldBe(0);
        var audit = (await TestData.ReadAuditRecordsAsync(Factory.ConnectionString, orderId)).Select(a => a.Action).ToList();
        audit.ShouldBe(["order.placed", "order.paid"], ignoreOrder: true);
    }

    [Fact]
    public async Task Us3_2_a_decline_is_402_keeps_the_hold_and_a_new_key_may_pay()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var attendee = Attendee();
        var placed = await PlaceAsync(attendee, eventId, (typeId, 1));
        var orderId = placed["id"]!.GetValue<Guid>();

        var response = await PostAsync(attendee, PayRoute(orderId), new { paymentToken = "tok_sandbox_decline_insufficient_funds" });

        var problem = await ProblemAsync(response, HttpStatusCode.PaymentRequired);
        problem["type"]!.GetValue<string>().ShouldEndWith("/payment-declined");
        problem["declineReason"]!.GetValue<string>().ShouldBe("Insufficient funds.");
        problem["declinedPaymentCount"]!.GetValue<int>().ShouldBe(1);
        problem["holdExpiresAt"]!.GetValue<DateTimeOffset>().ShouldBe(placed["holdExpiresAt"]!.GetValue<DateTimeOffset>());
        var current = (await ReadJsonAsync(await attendee.GetAsync(MyOrder(orderId))))["data"]!;
        current["status"]!.GetValue<string>().ShouldBe("awaitingPayment");
        current["payment"]!["outcome"]!.GetValue<string>().ShouldBe("declined");
        current["tickets"]!.AsArray().ShouldBeEmpty();
        (await PayAsync(attendee, orderId))["status"]!.GetValue<string>().ShouldBe("paid");
    }

    [Theory]
    [InlineData("expired")]
    [InlineData("cancelled")]
    [InlineData("paid")]
    [InlineData("refunded")]
    public async Task Us3_4_an_order_that_cannot_be_paid_is_a_400_and_nothing_is_charged(string state)
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var orderId = await OrderTestHelpers.InsertOrderAsync(
            Factory.ConnectionString,
            TestData.OrganizerA,
            eventId,
            "attendee-1",
            state == "expired" ? "awaiting_payment" : state,
            [new OrderTestHelpers.LineSpec(typeId, 1)],
            holdExpiresAt: state == "expired" ? DateTimeOffset.UtcNow.AddMinutes(-1) : null,
            placedAt: state == "expired" ? DateTimeOffset.UtcNow.AddMinutes(-16) : null,
            tickets: state is "paid" or "refunded");

        var response = await PostAsync(Attendee(), PayRoute(orderId), new { paymentToken = SuccessToken });

        (await FieldErrorAsync(response, "orderId")).ShouldBe($"This order can't be paid because it is {state}.");
        Factory.Payments.ChargeCalls.ShouldBe(0);
    }

    [Fact]
    public async Task A_deleted_event_makes_an_awaiting_order_unpayable()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var attendee = Attendee();
        var orderId = (await PlaceAsync(attendee, eventId, (typeId, 1)))["id"]!.GetValue<Guid>();
        (await Client.DeleteAsync($"/api/v1/events/{eventId}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var response = await PostAsync(attendee, PayRoute(orderId), new { paymentToken = SuccessToken });

        (await FieldErrorAsync(response, "orderId")).ShouldContain("can't be paid");
        Factory.Payments.ChargeCalls.ShouldBe(0);
    }

    [Fact]
    public async Task An_invalid_token_is_a_400_on_payment_token_with_no_charge_and_not_counted_as_a_decline()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var attendee = Attendee();
        var orderId = (await PlaceAsync(attendee, eventId, (typeId, 1)))["id"]!.GetValue<Guid>();

        var response = await PostAsync(attendee, PayRoute(orderId), new { paymentToken = "tok_sandbox_invalid" });

        (await FieldErrorAsync(response, "paymentToken")).ShouldBe("The payment token was rejected by the payment provider.");
        Factory.Payments.Charges.ShouldBeEmpty();
        (await OrderTestHelpers.ScalarAsync<int>(Factory.ConnectionString, "SELECT declined_payment_count FROM orders WHERE id = @id", orderId)).ShouldBe(0);
    }

    [Fact]
    public async Task A_missing_payment_token_is_a_400()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var attendee = Attendee();
        var orderId = (await PlaceAsync(attendee, eventId, (typeId, 1)))["id"]!.GetValue<Guid>();

        (await FieldErrorAsync(await PostAsync(attendee, PayRoute(orderId), new { }), "paymentToken")).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task The_sixth_attempt_after_five_declines_is_a_400()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var attendee = Attendee();
        var orderId = (await PlaceAsync(attendee, eventId, (typeId, 1)))["id"]!.GetValue<Guid>();
        for (var i = 0; i < 5; i++)
        {
            (await PostAsync(attendee, PayRoute(orderId), new { paymentToken = "tok_sandbox_decline_card_declined" })).StatusCode.ShouldBe(HttpStatusCode.PaymentRequired);
        }

        var response = await PostAsync(attendee, PayRoute(orderId), new { paymentToken = SuccessToken });

        (await FieldErrorAsync(response, "orderId")).ShouldBe("This order had 5 declined payments; place a new order.");
    }

    [Fact]
    public async Task Another_attendees_order_cannot_be_paid()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var orderId = (await PlaceAsync(Attendee(1), eventId, (typeId, 1)))["id"]!.GetValue<Guid>();

        (await PostAsync(Attendee(2), PayRoute(orderId), new { paymentToken = SuccessToken })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        Factory.Payments.ChargeCalls.ShouldBe(0);
    }

    [Fact]
    public async Task Us3_3_an_unavailable_provider_is_503_and_a_retry_with_the_same_key_charges_once()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var attendee = Attendee();
        var orderId = (await PlaceAsync(attendee, eventId, (typeId, 1)))["id"]!.GetValue<Guid>();

        var failed = await PostAsync(attendee, PayRoute(orderId), new { paymentToken = "tok_sandbox_unavailable" }, "retry-key");
        var problem = await ProblemAsync(failed, HttpStatusCode.ServiceUnavailable);
        problem["type"]!.GetValue<string>().ShouldEndWith("/payment-unavailable");
        failed.Headers.RetryAfter.ShouldNotBeNull();
        (await ReadJsonAsync(await attendee.GetAsync(MyOrder(orderId))))["data"]!["status"]!.GetValue<string>().ShouldBe("awaitingPayment");

        var retried = await PostAsync(attendee, PayRoute(orderId), new { paymentToken = SuccessToken }, "retry-key");

        retried.StatusCode.ShouldBe(HttpStatusCode.OK, await retried.Content.ReadAsStringAsync());
        Factory.Payments.Charges.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_slow_provider_is_503_then_the_order_resolves_to_paid_with_exactly_one_charge()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var attendee = Attendee();
        var orderId = (await PlaceAsync(attendee, eventId, (typeId, 1)))["id"]!.GetValue<Guid>();

        var slow = await PostAsync(attendee, PayRoute(orderId), new { paymentToken = "tok_sandbox_slow" }, "slow-key");
        slow.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);

        var order = (await ReadJsonAsync(await attendee.GetAsync(MyOrder(orderId))))["data"]!;

        order["status"]!.GetValue<string>().ShouldBe("paid");
        order["tickets"]!.AsArray().Count.ShouldBe(1);
        Factory.Payments.Charges.ShouldHaveSingleItem();
        (await OrderTestHelpers.ScalarAsync<long>(Factory.ConnectionString, "SELECT count(*) FROM payments WHERE order_id = @id AND outcome = 'succeeded'", orderId)).ShouldBe(1);
    }

    [Fact]
    public async Task A_new_key_while_a_payment_is_unknown_is_409()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var attendee = Attendee();
        var orderId = (await PlaceAsync(attendee, eventId, (typeId, 1)))["id"]!.GetValue<Guid>();
        Factory.Payments.LookupsUnavailable = true;
        (await PostAsync(attendee, PayRoute(orderId), new { paymentToken = "tok_sandbox_slow" }, "first")).StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);

        var second = await PostAsync(attendee, PayRoute(orderId), new { paymentToken = SuccessToken }, "second");

        second.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ProblemAsync(second, HttpStatusCode.Conflict))["detail"]!.GetValue<string>().ShouldBe("A payment for this order is in progress.");
        Factory.Payments.LookupsUnavailable = false;
    }

    [Fact]
    public async Task Us3_7_cancelling_frees_the_tickets_at_once_and_the_order_can_no_longer_be_paid()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync(quantity: 10);
        var attendee = Attendee();
        var orderId = (await PlaceAsync(attendee, eventId, (typeId, 4)))["id"]!.GetValue<Guid>();
        (await AvailableAsync(eventId, typeId)).ShouldBe(6);

        var response = await attendee.PostAsync(CancelRoute(orderId), null);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ReadJsonAsync(response))["data"]!["status"]!.GetValue<string>().ShouldBe("cancelled");
        (await AvailableAsync(eventId, typeId)).ShouldBe(10);
        (await FieldErrorAsync(await PostAsync(attendee, PayRoute(orderId), new { paymentToken = SuccessToken }), "orderId")).ShouldContain("cancelled");
        (await TestData.ReadAuditRecordsAsync(Factory.ConnectionString, orderId)).Select(a => a.Action).ShouldContain("order.cancelled");
    }

    /// <summary>T127, FR-307, FR-318: another attendee of the same organizer can neither cancel nor pay someone else's order.</summary>
    [Fact]
    public async Task Another_attendee_cannot_cancel_or_pay_the_order_and_it_stays_held()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync(quantity: 10);
        var orderId = (await PlaceAsync(Attendee(1), eventId, (typeId, 2)))["id"]!.GetValue<Guid>();
        var other = Attendee(2);

        (await other.PostAsync(CancelRoute(orderId), null)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PostAsync(other, PayRoute(orderId), new { paymentToken = SuccessToken })).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        Factory.Payments.ChargeCalls.ShouldBe(0);
        (await AvailableAsync(eventId, typeId)).ShouldBe(8);
        (await OrderTestHelpers.ScalarAsync<string>(Factory.ConnectionString, "SELECT status FROM orders WHERE id = @id", orderId)).ShouldBe("awaiting_payment");
    }

    [Fact]
    public async Task Cancelling_twice_a_paid_a_zero_total_or_an_expired_order_is_a_400()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var free = await InsertTicketTypeAsync(eventId, price: 0m, name: "Free");
        var attendee = Attendee();
        var cancelled = (await PlaceAsync(attendee, eventId, (typeId, 1)))["id"]!.GetValue<Guid>();
        await attendee.PostAsync(CancelRoute(cancelled), null);
        var paid = (await PlaceAsync(attendee, eventId, (typeId, 1)))["id"]!.GetValue<Guid>();
        await PayAsync(attendee, paid);
        var zero = (await PlaceAsync(attendee, eventId, (free, 1)))["id"]!.GetValue<Guid>();
        var expired = await OrderTestHelpers.InsertOrderAsync(
            Factory.ConnectionString, TestData.OrganizerA, eventId, "attendee-1", "awaiting_payment", [new OrderTestHelpers.LineSpec(typeId, 1)],
            holdExpiresAt: DateTimeOffset.UtcNow.AddMinutes(-1), placedAt: DateTimeOffset.UtcNow.AddMinutes(-20));

        foreach (var id in new[] { cancelled, paid, zero, expired })
        {
            (await FieldErrorAsync(await attendee.PostAsync(CancelRoute(id), null), "orderId")).ShouldBe("Only orders awaiting payment can be cancelled.");
        }
    }

    [Fact]
    public async Task Another_attendees_order_cannot_be_cancelled()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var orderId = (await PlaceAsync(Attendee(1), eventId, (typeId, 1)))["id"]!.GetValue<Guid>();

        (await Attendee(2).PostAsync(CancelRoute(orderId), null)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
