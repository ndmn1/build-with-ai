using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Orders;
using static Acme.Ticketing.UnitTests.Domain.Orders.OrderTestData;

namespace Acme.Ticketing.UnitTests.Domain.Orders;

/// <summary>data-model.md "State transitions": every payment row, including the late-charge reversal (T058).</summary>
public sealed class OrderPaymentTests
{
    [Fact]
    public void Starting_a_payment_adds_a_pending_charge_of_the_total_keyed_by_its_own_id_and_sets_the_grace_period()
    {
        var (order, _) = Awaiting();

        var charge = order.StartPayment("pay-1", Now.AddMinutes(1), GraceMinutes, MaxDeclines);

        charge.Kind.ShouldBe(PaymentKind.Charge);
        charge.Outcome.ShouldBe(PaymentOutcome.Pending);
        charge.Amount.ShouldBe(75.00m);
        charge.Currency.ShouldBe("EUR");
        charge.RequestKey.ShouldBe("pay-1");
        charge.ProviderKey.ShouldBe(charge.Id.ToString());
        charge.AttemptedAt.ShouldBe(Now.AddMinutes(1));
        charge.IsInFlight.ShouldBeTrue();
        order.PaymentGraceEndsAt.ShouldBe(order.HoldExpiresAt!.Value.AddMinutes(GraceMinutes));
        order.LatestCharge.ShouldBe(charge);
    }

    [Fact]
    public void A_second_payment_while_one_is_in_flight_is_a_conflict()
    {
        var (order, _) = Awaiting();
        var first = order.StartPayment("pay-1", Now.AddMinutes(1), GraceMinutes, MaxDeclines);
        order.MarkPaymentUnknown(first.Id, Now.AddMinutes(1));

        Should.Throw<DomainConflictException>(() => order.StartPayment("pay-2", Now.AddMinutes(2), GraceMinutes, MaxDeclines))
            .Message.ShouldBe("A payment for this order is in progress.");
    }

    [Theory]
    [InlineData("expired")]
    [InlineData("cancelled")]
    [InlineData("paid")]
    [InlineData("refunded")]
    public void An_order_that_is_not_awaiting_payment_cannot_be_paid(string state)
    {
        Order order;
        var at = Now.AddMinutes(1);
        switch (state)
        {
            case "expired":
                (order, _) = Awaiting();
                at = order.HoldExpiresAt!.Value;
                break;
            case "cancelled":
                (order, _) = Awaiting();
                order.Cancel(at);
                break;
            case "paid":
                order = Paid();
                break;
            default:
                order = Paid();
                var refund = order.StartRefund("refund-1", at);
                order.CompleteRefund(refund.Id, "re_1", at);
                break;
        }

        var error = Should.Throw<DomainValidationException>(() => order.StartPayment("pay-2", at, GraceMinutes, MaxDeclines));

        error.Field.ShouldBe("orderId");
        error.Message.ShouldBe($"This order can't be paid because it is {state}.");
    }

    [Fact]
    public void Completing_the_charge_pays_the_order_issues_one_ticket_per_admission_and_clears_the_grace_period()
    {
        var (order, _) = Awaiting();
        var charge = order.StartPayment("pay-1", Now.AddMinutes(1), GraceMinutes, MaxDeclines);
        Clear(order);

        order.CompletePayment(charge.Id, "ch_sbx_1", Now.AddMinutes(2), NextCode);

        order.Status.ShouldBe(OrderStatus.Paid);
        order.PaidAt.ShouldBe(Now.AddMinutes(2));
        order.PaymentGraceEndsAt.ShouldBeNull();
        charge.Outcome.ShouldBe(PaymentOutcome.Succeeded);
        charge.ProviderReference.ShouldBe("ch_sbx_1");
        charge.CompletedAt.ShouldBe(Now.AddMinutes(2));
        order.Tickets.Count.ShouldBe(3);
        order.Tickets.Select(t => t.Code).Distinct().Count().ShouldBe(3);
        order.Tickets.ShouldAllBe(t => t.Status == TicketStatus.Valid && t.OrderLineId == order.Lines.Single().Id);
        var entry = AuditOf(order).ShouldHaveSingleItem();
        entry.Action.ShouldBe("order.paid");
        entry.BySystem.ShouldBeFalse();
        entry.Changes.Select(c => (c.Field, c.OldValue, c.NewValue)).ShouldBe(
        [
            ("status", "awaitingPayment", "paid"),
            ("amount", null, "75.00"),
            ("currency", null, "EUR"),
            ("providerReference", null, "ch_sbx_1"),
        ]);
    }

    [Fact]
    public void A_charge_started_before_the_hold_end_completes_after_it_while_the_grace_period_runs()
    {
        var (order, _) = Awaiting();
        var charge = order.StartPayment("pay-1", Now.AddMinutes(14), GraceMinutes, MaxDeclines);

        order.CompletePayment(charge.Id, "ch_1", order.HoldExpiresAt!.Value.AddMinutes(3), NextCode);

        order.Status.ShouldBe(OrderStatus.Paid);
        order.Tickets.Count.ShouldBe(3);
    }

    [Fact]
    public void Completing_a_charge_after_the_grace_end_is_refused_and_issues_no_tickets()
    {
        var (order, _) = Awaiting();
        var charge = order.StartPayment("pay-1", Now.AddMinutes(14), GraceMinutes, MaxDeclines);

        Should.Throw<InvalidOperationException>(() => order.CompletePayment(charge.Id, "ch_1", order.PaymentGraceEndsAt!.Value, NextCode));

        order.Status.ShouldBe(OrderStatus.AwaitingPayment);
        order.Tickets.ShouldBeEmpty();
        charge.Outcome.ShouldBe(PaymentOutcome.Pending);
    }

    [Fact]
    public void A_decline_counts_keeps_the_hold_clears_the_grace_period_and_writes_no_audit_entry()
    {
        var (order, _) = Awaiting();
        var hold = order.HoldExpiresAt;
        var charge = order.StartPayment("pay-1", Now.AddMinutes(1), GraceMinutes, MaxDeclines);
        Clear(order);

        order.DeclinePayment(charge.Id, "Insufficient funds.", Now.AddMinutes(2));

        charge.Outcome.ShouldBe(PaymentOutcome.Declined);
        charge.DeclineReason.ShouldBe("Insufficient funds.");
        order.DeclinedPaymentCount.ShouldBe(1);
        order.HoldExpiresAt.ShouldBe(hold);
        order.PaymentGraceEndsAt.ShouldBeNull();
        order.Status.ShouldBe(OrderStatus.AwaitingPayment);
        AuditOf(order).ShouldBeEmpty();
    }

    [Fact]
    public void After_the_decline_limit_no_further_payment_starts_and_rejections_do_not_count()
    {
        var (order, _) = Awaiting();
        var rejected = order.StartPayment("pay-rejected", Now.AddMinutes(1), GraceMinutes, MaxDeclines);
        order.RejectPayment(rejected.Id, "The payment token was rejected by the payment provider.", Now.AddMinutes(1));
        for (var i = 0; i < MaxDeclines; i++)
        {
            var attempt = order.StartPayment($"pay-{i}", Now.AddMinutes(1), GraceMinutes, MaxDeclines);
            order.DeclinePayment(attempt.Id, "Declined.", Now.AddMinutes(1));
        }

        order.DeclinedPaymentCount.ShouldBe(MaxDeclines);
        var error = Should.Throw<DomainValidationException>(() => order.StartPayment("pay-6", Now.AddMinutes(2), GraceMinutes, MaxDeclines));
        error.Field.ShouldBe("orderId");
        error.Message.ShouldBe("This order had 5 declined payments; place a new order.");
    }

    [Fact]
    public void A_rejected_token_fails_the_attempt_without_counting_and_writes_no_audit_entry()
    {
        var (order, _) = Awaiting();
        var charge = order.StartPayment("pay-1", Now.AddMinutes(1), GraceMinutes, MaxDeclines);
        Clear(order);

        order.RejectPayment(charge.Id, "rejected", Now.AddMinutes(1));

        charge.Outcome.ShouldBe(PaymentOutcome.Failed);
        order.DeclinedPaymentCount.ShouldBe(0);
        order.PaymentGraceEndsAt.ShouldBeNull();
        AuditOf(order).ShouldBeEmpty();
    }

    [Fact]
    public void An_unknown_outcome_keeps_the_grace_period_and_writes_no_audit_entry()
    {
        var (order, _) = Awaiting();
        var charge = order.StartPayment("pay-1", Now.AddMinutes(1), GraceMinutes, MaxDeclines);
        var grace = order.PaymentGraceEndsAt;
        Clear(order);

        order.MarkPaymentUnknown(charge.Id, Now.AddMinutes(1));

        charge.Outcome.ShouldBe(PaymentOutcome.Unknown);
        order.PaymentGraceEndsAt.ShouldBe(grace);
        AuditOf(order).ShouldBeEmpty();
        Should.Throw<InvalidOperationException>(() => order.MarkPaymentUnknown(charge.Id, Now.AddMinutes(1)));
    }

    [Fact]
    public void A_charge_the_provider_has_no_record_of_restarts_with_the_same_provider_key()
    {
        var (order, _) = Awaiting();
        var charge = order.StartPayment("pay-1", Now.AddMinutes(1), GraceMinutes, MaxDeclines);
        var providerKey = charge.ProviderKey;
        order.MarkPaymentUnknown(charge.Id, Now.AddMinutes(1));
        order.RejectPayment(charge.Id, Payment.NoChargeReason, Now.AddMinutes(3));

        order.RestartPayment(charge.Id, Now.AddMinutes(4), GraceMinutes);

        charge.Outcome.ShouldBe(PaymentOutcome.Pending);
        charge.ProviderKey.ShouldBe(providerKey);
        charge.AttemptedAt.ShouldBe(Now.AddMinutes(4));
        charge.CompletedAt.ShouldBeNull();
        charge.DeclineReason.ShouldBeNull();
        order.PaymentGraceEndsAt.ShouldNotBeNull();
    }

    [Fact]
    public void A_restart_is_refused_after_the_hold_end_and_for_a_declined_attempt()
    {
        var (order, _) = Awaiting();
        var charge = order.StartPayment("pay-1", Now.AddMinutes(1), GraceMinutes, MaxDeclines);
        order.RejectPayment(charge.Id, Payment.NoChargeReason, Now.AddMinutes(2));

        Should.Throw<DomainValidationException>(() => order.RestartPayment(charge.Id, order.HoldExpiresAt!.Value, GraceMinutes))
            .Message.ShouldBe("This order can't be paid because it is expired.");

        var (other, _) = Awaiting();
        var declined = other.StartPayment("pay-1", Now.AddMinutes(1), GraceMinutes, MaxDeclines);
        other.DeclinePayment(declined.Id, "Declined.", Now.AddMinutes(1));
        Should.Throw<InvalidOperationException>(() => other.RestartPayment(declined.Id, Now.AddMinutes(2), GraceMinutes));
    }

    [Fact]
    public void A_late_charge_leaves_the_order_expired_with_no_tickets_and_starts_a_reversal_without_audit_until_it_succeeds()
    {
        var (order, _) = Awaiting();
        var charge = order.StartPayment("pay-1", Now.AddMinutes(14), GraceMinutes, MaxDeclines);
        order.MarkPaymentUnknown(charge.Id, Now.AddMinutes(14));
        var late = order.PaymentGraceEndsAt!.Value.AddMinutes(1);
        Clear(order);

        var reversal = order.ReverseLateCharge(charge.Id, "ch_late", late);

        order.Status.ShouldBe(OrderStatus.Expired);
        order.ExpiredAt.ShouldBe(order.HoldExpiresAt!.Value.AddMinutes(GraceMinutes));
        order.Tickets.ShouldBeEmpty();
        charge.Outcome.ShouldBe(PaymentOutcome.Succeeded);
        charge.ProviderReference.ShouldBe("ch_late");
        reversal.Kind.ShouldBe(PaymentKind.Refund);
        reversal.ChargePaymentId.ShouldBe(charge.Id);
        reversal.RequestKey.ShouldBeNull();
        reversal.IsReversal.ShouldBeTrue();
        reversal.Outcome.ShouldBe(PaymentOutcome.Pending);
        reversal.Amount.ShouldBe(75.00m);
        AuditOf(order).Select(e => e.Action).ShouldBe(["order.expired"]);
        Clear(order);

        order.CompleteReversal(reversal.Id, "re_late", late.AddMinutes(1));

        order.Status.ShouldBe(OrderStatus.Expired);
        order.Tickets.ShouldBeEmpty();
        reversal.Outcome.ShouldBe(PaymentOutcome.Succeeded);
        var entry = AuditOf(order).ShouldHaveSingleItem();
        entry.Action.ShouldBe("order.charge-reversed");
        entry.BySystem.ShouldBeTrue();
        entry.Changes.Select(c => (c.Field, c.NewValue)).ShouldBe([("amount", "75.00"), ("currency", "EUR"), ("providerReference", "re_late")]);
    }

    [Fact]
    public void A_late_charge_is_not_reversed_while_the_order_still_holds_its_tickets()
    {
        var (order, _) = Awaiting();
        var charge = order.StartPayment("pay-1", Now.AddMinutes(1), GraceMinutes, MaxDeclines);

        Should.Throw<InvalidOperationException>(() => order.ReverseLateCharge(charge.Id, "ch", Now.AddMinutes(2)));
    }

    [Fact]
    public void A_declined_reversal_only_declines_the_attempt_and_a_retry_adds_a_new_one()
    {
        var (order, _) = Awaiting();
        var charge = order.StartPayment("pay-1", Now.AddMinutes(14), GraceMinutes, MaxDeclines);
        var late = order.PaymentGraceEndsAt!.Value.AddMinutes(1);
        var reversal = order.ReverseLateCharge(charge.Id, "ch_late", late);
        Clear(order);

        order.FailReversal(reversal.Id, "Declined.", late);

        reversal.Outcome.ShouldBe(PaymentOutcome.Declined);
        order.Status.ShouldBe(OrderStatus.Expired);
        AuditOf(order).ShouldBeEmpty();

        var retry = order.RetryReversal(charge.Id, late);
        retry.ShouldNotBe(reversal);
        retry.ProviderKey.ShouldNotBe(reversal.ProviderKey);
        retry.IsReversal.ShouldBeTrue();
    }

    [Fact]
    public void A_reversal_the_provider_has_no_record_of_is_restarted_with_the_same_provider_key()
    {
        var (order, _) = Awaiting();
        var charge = order.StartPayment("pay-1", Now.AddMinutes(14), GraceMinutes, MaxDeclines);
        var late = order.PaymentGraceEndsAt!.Value.AddMinutes(1);
        var reversal = order.ReverseLateCharge(charge.Id, "ch_late", late);
        order.MarkRefundUnknown(reversal.Id, late);
        order.MarkRefundNotFound(reversal.Id, late);

        order.RestartRefund(reversal.Id, late.AddMinutes(1));

        reversal.Outcome.ShouldBe(PaymentOutcome.Pending);
        reversal.ProviderKey.ShouldBe(reversal.Id.ToString());
    }

    [Fact]
    public void Payment_methods_refuse_unknown_or_settled_attempts()
    {
        var (order, _) = Awaiting();
        var charge = order.StartPayment("pay-1", Now.AddMinutes(1), GraceMinutes, MaxDeclines);
        order.DeclinePayment(charge.Id, "Declined.", Now.AddMinutes(1));

        Should.Throw<InvalidOperationException>(() => order.DeclinePayment(charge.Id, "Declined.", Now.AddMinutes(1)));
        Should.Throw<InvalidOperationException>(() => order.CompletePayment(Guid.CreateVersion7(), "x", Now, NextCode));
        Should.Throw<InvalidOperationException>(() => order.CompleteReversal(charge.Id, "x", Now));
    }

    [Fact]
    public void A_decline_reason_is_cut_to_200_characters()
    {
        var (order, _) = Awaiting();
        var charge = order.StartPayment("pay-1", Now.AddMinutes(1), GraceMinutes, MaxDeclines);

        order.DeclinePayment(charge.Id, new string('r', 500), Now.AddMinutes(1));

        charge.DeclineReason!.Length.ShouldBe(200);
    }

    [Fact]
    public void Attempts_to_resolve_are_the_unknown_ones_and_the_stale_pending_ones()
    {
        var (order, _) = Awaiting();
        var unknown = order.StartPayment("pay-1", Now, GraceMinutes, MaxDeclines);
        order.MarkPaymentUnknown(unknown.Id, Now);
        order.RejectPayment(unknown.Id, Payment.NoChargeReason, Now);
        var pending = order.StartPayment("pay-2", Now.AddMinutes(1), GraceMinutes, MaxDeclines);

        order.AttemptsToResolve(Now.AddMinutes(1)).ShouldBeEmpty();
        order.AttemptsToResolve(Now.AddMinutes(1).AddTicks(10)).ShouldBe([pending]);
        order.MarkPaymentUnknown(pending.Id, Now.AddMinutes(1));
        order.AttemptsToResolve(Now).ShouldBe([pending]);
        order.FindCharge("pay-2").ShouldBe(pending);
        order.FindCharge("pay-3").ShouldBeNull();
    }
}
