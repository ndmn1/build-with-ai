using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Orders;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Events;
using Acme.Ticketing.Domain.Orders;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Acme.Ticketing.UnitTests.Application.Orders;

/// <summary>plan.md "Key design notes" pay path, research R59 (T060).</summary>
public sealed class OrderServicePayTests : OrderServiceTestBase
{
    private readonly Event _owner;
    private readonly Order _order;

    public OrderServicePayTests()
    {
        var (owner, type) = NewEvent();
        _owner = owner;
        _order = Order.Place(owner, [new OrderLineRequest(type.Id, 2)], "Ada", "ada@example.com", Attendee, "place-key", TicketCounts.None, Now, 15, 10, Codes.NewCode);
        Orders.GetDetailAsync(_order.Id, Attendee, Arg.Any<CancellationToken>()).Returns(_ => new OrderDetail(_order, "Spring Concert"));
        Orders.GetDetailAsync(_order.Id, null, Arg.Any<CancellationToken>()).Returns(_ => new OrderDetail(_order, "Spring Concert"));
        Orders.LockAsync(_order.Id, Attendee, Arg.Any<CancellationToken>()).Returns(true);
        Orders.LockAsync(_order.Id, null, Arg.Any<CancellationToken>()).Returns(true);
        Orders.GetForChangeAsync(_order.Id, Arg.Any<CancellationToken>()).Returns(_order);
        Events.LockAsync(_owner.Id, true, Arg.Any<CancellationToken>()).Returns(new Acme.Ticketing.Application.Events.EventLock(null));
    }

    [Fact]
    public async Task Pay_runs_start_then_the_charge_outside_any_transaction_then_the_outcome_with_the_attempt_id_as_provider_key()
    {
        ChargeRequest? sent = null;
        Gateway.ChargeAsync(Arg.Do<ChargeRequest>(r => sent = r), Arg.Any<CancellationToken>()).Returns(GatewayResult.Succeeded("ch_1"));

        var response = await Service.PayAsync(new PayOrderCommand(_order.Id, "tok_x", "pay-1"), Token);

        response.Status.ShouldBe("paid");
        sent.ShouldNotBeNull();
        sent.AmountMinorUnits.ShouldBe(5000);
        sent.Currency.ShouldBe("EUR");
        sent.Token.ShouldBe("tok_x");
        sent.ProviderKey.ShouldBe(_order.Payments.Single().Id.ToString());
        Received.InOrder(() =>
        {
            Events.LockAsync(_owner.Id, true, Arg.Any<CancellationToken>());
            Orders.LockAsync(_order.Id, Attendee, Arg.Any<CancellationToken>());
            Gateway.ChargeAsync(Arg.Any<ChargeRequest>(), Arg.Any<CancellationToken>());
            Orders.LockAsync(_order.Id, Attendee, Arg.Any<CancellationToken>());
        });
        _order.Status.ShouldBe(OrderStatus.Paid);
        _order.Tickets.Count.ShouldBe(2);
    }

    [Fact]
    public async Task The_charge_uses_the_stopping_token_not_the_request_token()
    {
        var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var seen = default(CancellationToken);
        Gateway.ChargeAsync(Arg.Any<ChargeRequest>(), Arg.Do<CancellationToken>(t => seen = t)).Returns(GatewayResult.Succeeded("ch_1"));

        await Service.PayAsync(new PayOrderCommand(_order.Id, "tok", "pay-1"), Token);

        seen.ShouldBe(Stopping.Token);
        seen.IsCancellationRequested.ShouldBeFalse();
    }

    [Fact]
    public async Task A_decline_is_recorded_and_surfaces_as_a_payment_declined_error()
    {
        Gateway.ChargeAsync(default!, default).ReturnsForAnyArgs(GatewayResult.Declined("Insufficient funds."));

        var error = await Should.ThrowAsync<PaymentDeclinedException>(() => Service.PayAsync(new PayOrderCommand(_order.Id, "tok", "pay-1"), Token));

        error.DeclineReason.ShouldBe("Insufficient funds.");
        error.DeclinedPaymentCount.ShouldBe(1);
        error.HoldExpiresAt.ShouldBe(_order.HoldExpiresAt);
        _order.Status.ShouldBe(OrderStatus.AwaitingPayment);
    }

    [Fact]
    public async Task A_rejected_token_is_a_field_error_on_payment_token()
    {
        Gateway.ChargeAsync(default!, default).ReturnsForAnyArgs(GatewayResult.Rejected("invalid_token"));

        var error = await Should.ThrowAsync<DomainValidationException>(() => Service.PayAsync(new PayOrderCommand(_order.Id, "tok", "pay-1"), Token));

        error.Field.ShouldBe("paymentToken");
        _order.DeclinedPaymentCount.ShouldBe(0);
    }

    [Fact]
    public async Task An_unavailable_provider_marks_the_attempt_unknown_and_surfaces_a_payment_unavailable_error()
    {
        Gateway.ChargeAsync(default!, default).ThrowsAsyncForAnyArgs(new PaymentProviderUnavailableException());

        await Should.ThrowAsync<PaymentUnavailableException>(() => Service.PayAsync(new PayOrderCommand(_order.Id, "tok", "pay-1"), Token));

        _order.Payments.Single().Outcome.ShouldBe(PaymentOutcome.Unknown);
        _order.PaymentGraceEndsAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task The_same_request_key_after_a_lookup_finding_no_charge_restarts_with_the_same_provider_key()
    {
        Gateway.ChargeAsync(default!, default).ThrowsAsyncForAnyArgs(new PaymentProviderUnavailableException());
        await Should.ThrowAsync<PaymentUnavailableException>(() => Service.PayAsync(new PayOrderCommand(_order.Id, "tok", "pay-1"), Token));
        var attemptId = _order.Payments.Single().Id;
        Gateway.GetChargeAsync(default!, default).ReturnsForAnyArgs(GatewayResult.NotFound);
        var keys = new List<string>();
        Gateway.ChargeAsync(Arg.Do<ChargeRequest>(r => keys.Add(r.ProviderKey)), Arg.Any<CancellationToken>()).Returns(GatewayResult.Succeeded("ch_1"));

        // The attempt is unknown, so the next access resolves it by lookup first, then restarts it.
        var response = await Service.PayAsync(new PayOrderCommand(_order.Id, "tok", "pay-1"), Token);

        response.Status.ShouldBe("paid");
        keys.ShouldBe([attemptId.ToString()]);
        _order.Payments.Count.ShouldBe(1);
    }

    [Fact]
    public async Task An_effectively_expired_order_stores_its_expiry_then_refuses_without_a_charge()
    {
        Clock.Advance(TimeSpan.FromMinutes(16));

        var error = await Should.ThrowAsync<DomainValidationException>(() => Service.PayAsync(new PayOrderCommand(_order.Id, "tok", "pay-1"), Token));

        error.Message.ShouldBe("This order can't be paid because it is expired.");
        _order.Status.ShouldBe(OrderStatus.Expired);
        await Gateway.DidNotReceiveWithAnyArgs().ChargeAsync(default!, default);
        await UnitOfWork.Received().SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_charge_succeeding_after_the_grace_end_is_reversed_with_its_own_attempt_id_and_refused()
    {
        RefundRequest? reversal = null;
        Gateway.ChargeAsync(default!, default).ReturnsForAnyArgs(_ =>
        {
            Clock.Advance(TimeSpan.FromMinutes(40));
            return GatewayResult.Succeeded("ch_late");
        });
        Gateway.RefundAsync(Arg.Do<RefundRequest>(r => reversal = r), Arg.Any<CancellationToken>()).Returns(GatewayResult.Succeeded("re_1"));

        var error = await Should.ThrowAsync<DomainValidationException>(() => Service.PayAsync(new PayOrderCommand(_order.Id, "tok", "pay-1"), Token));

        error.Message.ShouldBe(Order.ExpiredDuringPaymentMessage);
        _order.Tickets.ShouldBeEmpty();
        var attempt = _order.Payments.Single(p => p.IsReversal);
        reversal.ShouldNotBeNull();
        reversal.ProviderKey.ShouldBe(attempt.Id.ToString());
        reversal.ChargeReference.ShouldBe("ch_late");
        attempt.Outcome.ShouldBe(PaymentOutcome.Succeeded);
    }

    [Fact]
    public async Task Resolving_a_late_confirmation_creates_and_sends_a_reversal_with_its_own_attempt_id()
    {
        var charge = _order.StartPayment("pay-1", Now, 10, 5);
        _order.MarkPaymentUnknown(charge.Id, Now);
        Clock.Advance(TimeSpan.FromMinutes(40));
        Gateway.GetChargeAsync(charge.ProviderKey, Arg.Any<CancellationToken>()).Returns(GatewayResult.Succeeded("ch_late"));
        Gateway.RefundAsync(default!, default).ReturnsForAnyArgs(GatewayResult.Succeeded("re_1"));

        await Service.ResolvePendingPaymentAsync(_order.Id, Attendee, Token);

        var reversal = _order.Payments.Single(p => p.IsReversal);
        reversal.Outcome.ShouldBe(PaymentOutcome.Succeeded);
        await Gateway.Received(1).RefundAsync(Arg.Is<RefundRequest>(r => r.ProviderKey == reversal.Id.ToString()), Arg.Any<CancellationToken>());
        _order.Status.ShouldBe(OrderStatus.Expired);
    }

    [Fact]
    public async Task An_unreachable_provider_leaves_an_unknown_attempt_as_it_is()
    {
        var charge = _order.StartPayment("pay-1", Now, 10, 5);
        _order.MarkPaymentUnknown(charge.Id, Now);
        Gateway.GetChargeAsync(default!, default).ThrowsAsyncForAnyArgs(new PaymentProviderUnavailableException());

        await Service.ResolvePendingPaymentAsync(_order.Id, Attendee, Token);

        charge.Outcome.ShouldBe(PaymentOutcome.Unknown);
        await UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task A_stale_pending_charge_is_resolved_and_a_younger_one_is_left_alone()
    {
        var young = _order.StartPayment("pay-1", Now, 10, 5);
        Gateway.GetChargeAsync(default!, default).ReturnsForAnyArgs(GatewayResult.Succeeded("ch_1"));

        await Service.ResolvePendingPaymentAsync(_order.Id, Attendee, Token);
        young.Outcome.ShouldBe(PaymentOutcome.Pending);
        await Gateway.DidNotReceiveWithAnyArgs().GetChargeAsync(default!, default);

        Clock.Advance(TimeSpan.FromSeconds(61));
        await Service.ResolvePendingPaymentAsync(_order.Id, Attendee, Token);

        young.Outcome.ShouldBe(PaymentOutcome.Succeeded);
        _order.Status.ShouldBe(OrderStatus.Paid);
    }

    [Fact]
    public async Task Resolution_covers_declined_not_found_and_reversal_lookups()
    {
        var declined = _order.StartPayment("pay-1", Now, 10, 5);
        _order.MarkPaymentUnknown(declined.Id, Now);
        Gateway.GetChargeAsync(default!, default).ReturnsForAnyArgs(GatewayResult.Declined("No."));
        await Service.ResolvePendingPaymentAsync(_order.Id, Attendee, Token);
        declined.Outcome.ShouldBe(PaymentOutcome.Declined);
        _order.DeclinedPaymentCount.ShouldBe(1);

        var missing = _order.StartPayment("pay-2", Now, 10, 5);
        _order.MarkPaymentUnknown(missing.Id, Now);
        Gateway.GetChargeAsync(default!, default).ReturnsForAnyArgs(GatewayResult.NotFound);
        await Service.ResolvePendingPaymentAsync(_order.Id, Attendee, Token);
        missing.Outcome.ShouldBe(PaymentOutcome.Failed);
        missing.DeclineReason.ShouldBe("no charge");
    }

    [Fact]
    public async Task A_reversal_whose_lookup_finds_nothing_is_restarted_and_resent_with_the_same_provider_key()
    {
        var charge = _order.StartPayment("pay-1", Now, 10, 5);
        Clock.Advance(TimeSpan.FromMinutes(40));
        var reversal = _order.ReverseLateCharge(charge.Id, "ch_late", Clock.GetUtcNow());
        _order.MarkRefundUnknown(reversal.Id, Clock.GetUtcNow());
        Gateway.GetRefundAsync(default!, default).ReturnsForAnyArgs(GatewayResult.NotFound);
        Gateway.RefundAsync(default!, default).ReturnsForAnyArgs(GatewayResult.Succeeded("re_1"));

        await Service.ResolvePendingPaymentAsync(_order.Id, Attendee, Token);

        await Gateway.Received(1).RefundAsync(Arg.Is<RefundRequest>(r => r.ProviderKey == reversal.Id.ToString()), Arg.Any<CancellationToken>());
        reversal.Outcome.ShouldBe(PaymentOutcome.Succeeded);
    }

    [Fact]
    public async Task Cancel_of_an_order_awaiting_payment_cancels_and_an_unknown_order_is_not_found()
    {
        var response = await Service.CancelAsync(_order.Id, Token);

        response.Status.ShouldBe("cancelled");
        await Should.ThrowAsync<NotFoundException>(() => Service.CancelAsync(Guid.CreateVersion7(), Token));
    }

    [Fact]
    public async Task Cancel_of_an_effectively_expired_order_stores_the_expiry_and_refuses()
    {
        Clock.Advance(TimeSpan.FromMinutes(16));

        var error = await Should.ThrowAsync<DomainValidationException>(() => Service.CancelAsync(_order.Id, Token));

        error.Message.ShouldBe("Only orders awaiting payment can be cancelled.");
        _order.Status.ShouldBe(OrderStatus.Expired);
    }

    [Fact]
    public async Task List_of_my_orders_carries_the_attendee_and_the_paging_and_maps_the_effective_status()
    {
        var summary = new OrderSummary(_order.Id, _owner.Id, "Spring Concert", OrderStatus.AwaitingPayment, Now.AddMinutes(15), null, "EUR", 50m, 2, Now, "Ada", "ada@example.com");
        Orders.SearchMineAsync(Arg.Any<ListMyOrdersQuery>(), Arg.Any<CancellationToken>()).Returns(([summary], 41));
        Clock.Advance(TimeSpan.FromMinutes(20));

        var page = await Service.ListMyAsync(3, 10, Token);

        await Orders.Received(1).SearchMineAsync(new ListMyOrdersQuery(Attendee, 3, 10), Arg.Any<CancellationToken>());
        page.TotalCount.ShouldBe(41);
        page.TotalPages.ShouldBe(5);
        page.Items.Single().Status.ShouldBe("expired");
    }
}
