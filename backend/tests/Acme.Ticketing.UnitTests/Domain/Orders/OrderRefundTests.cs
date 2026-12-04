using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Orders;
using static Acme.Ticketing.UnitTests.Domain.Orders.OrderTestData;

namespace Acme.Ticketing.UnitTests.Domain.Orders;

/// <summary>data-model.md "State transitions": the refund rows (T089).</summary>
public sealed class OrderRefundTests
{
    [Fact]
    public void Starting_a_refund_adds_a_pending_refund_of_the_total_for_the_succeeded_charge()
    {
        var order = Paid();
        var charge = order.Payments.Single();

        var refund = order.StartRefund("refund-1", Now.AddMinutes(5));

        refund.Kind.ShouldBe(PaymentKind.Refund);
        refund.Outcome.ShouldBe(PaymentOutcome.Pending);
        refund.Amount.ShouldBe(75.00m);
        refund.RequestKey.ShouldBe("refund-1");
        refund.ChargePaymentId.ShouldBe(charge.Id);
        refund.IsReversal.ShouldBeFalse();
        order.Status.ShouldBe(OrderStatus.Paid);
    }

    [Fact]
    public void Completing_the_refund_voids_every_ticket_and_raises_one_refunded_entry()
    {
        var order = Paid();
        var refund = order.StartRefund("refund-1", Now.AddMinutes(5));

        order.CompleteRefund(refund.Id, "re_sbx_1", Now.AddMinutes(6));

        order.Status.ShouldBe(OrderStatus.Refunded);
        order.RefundedAt.ShouldBe(Now.AddMinutes(6));
        order.Tickets.ShouldAllBe(t => t.Status == TicketStatus.Void);
        order.SellsTickets.ShouldBeFalse();
        refund.Outcome.ShouldBe(PaymentOutcome.Succeeded);
        var entry = AuditOf(order).ShouldHaveSingleItem();
        entry.Action.ShouldBe("order.refunded");
        entry.BySystem.ShouldBeFalse();
        entry.Changes.Select(c => (c.Field, c.OldValue, c.NewValue)).ShouldBe(
        [
            ("status", "paid", "refunded"),
            ("amount", null, "75.00"),
            ("currency", null, "EUR"),
            ("providerReference", null, "re_sbx_1"),
        ]);
    }

    [Fact]
    public void A_refunded_order_is_already_refunded()
    {
        var order = Paid();
        var refund = order.StartRefund("refund-1", Now);
        order.CompleteRefund(refund.Id, "re", Now);

        var error = Should.Throw<DomainValidationException>(() => order.StartRefund("refund-2", Now));

        error.Field.ShouldBe("orderId");
        error.Message.ShouldBe("This order is already refunded.");
    }

    [Fact]
    public void Only_paid_orders_can_be_refunded()
    {
        var (awaiting, _) = Awaiting();
        var (cancelled, _) = Awaiting();
        cancelled.Cancel(Now);
        var (expired, _) = Awaiting();
        expired.Expire(expired.HoldExpiresAt!.Value);

        foreach (var order in new[] { awaiting, cancelled, expired })
        {
            Should.Throw<DomainValidationException>(() => order.StartRefund("refund-1", Now)).Message.ShouldBe("Only paid orders can be refunded.");
        }
    }

    [Fact]
    public void A_second_refund_while_one_is_pending_or_unknown_is_a_conflict()
    {
        var order = Paid();
        var refund = order.StartRefund("refund-1", Now);

        Should.Throw<DomainConflictException>(() => order.StartRefund("refund-2", Now)).Message.ShouldBe("A refund for this order is in progress.");
        order.MarkRefundUnknown(refund.Id, Now);
        Should.Throw<DomainConflictException>(() => order.StartRefund("refund-2", Now));
    }

    [Fact]
    public void A_declined_refund_leaves_the_order_paid_with_valid_tickets_and_no_audit_entry()
    {
        var order = Paid();
        var refund = order.StartRefund("refund-1", Now);

        order.FailRefund(refund.Id, "Refund window closed.", Now);

        refund.Outcome.ShouldBe(PaymentOutcome.Declined);
        refund.DeclineReason.ShouldBe("Refund window closed.");
        order.Status.ShouldBe(OrderStatus.Paid);
        order.Tickets.ShouldAllBe(t => t.Status == TicketStatus.Valid);
        AuditOf(order).ShouldBeEmpty();
        order.StartRefund("refund-1", Now).ShouldNotBe(refund);
    }

    [Fact]
    public void A_refund_the_provider_has_no_record_of_restarts_with_the_same_provider_key_and_other_attempts_do_not()
    {
        var order = Paid();
        var refund = order.StartRefund("refund-1", Now);
        var key = refund.ProviderKey;
        order.MarkRefundUnknown(refund.Id, Now);
        order.MarkRefundNotFound(refund.Id, Now.AddMinutes(1));

        order.RestartRefund(refund.Id, Now.AddMinutes(2));

        refund.Outcome.ShouldBe(PaymentOutcome.Pending);
        refund.ProviderKey.ShouldBe(key);

        var other = Paid();
        var declined = other.StartRefund("refund-1", Now);
        other.FailRefund(declined.Id, "No.", Now);
        Should.Throw<InvalidOperationException>(() => other.RestartRefund(declined.Id, Now));
    }

    [Fact]
    public void Completing_or_failing_a_reversal_as_a_refund_and_a_refund_of_an_unpaid_order_are_refused()
    {
        var (order, _) = Awaiting();
        var charge = order.StartPayment("pay-1", Now.AddMinutes(14), GraceMinutes, MaxDeclines);
        var reversal = order.ReverseLateCharge(charge.Id, "ch", order.PaymentGraceEndsAt!.Value);

        Should.Throw<InvalidOperationException>(() => order.CompleteRefund(reversal.Id, "re", Now));
        Should.Throw<InvalidOperationException>(() => order.FailRefund(reversal.Id, "no", Now));
    }

    [Fact]
    public void A_zero_total_order_refund_is_an_attempt_of_0_without_a_charge()
    {
        var owner = NewEvent();
        var order = Place(owner, [new OrderLineRequest(AddType(owner, price: 0m).Id, 2)]);

        var refund = order.StartRefund("refund-1", Now);
        order.CompleteRefund(refund.Id, null, Now);

        refund.Amount.ShouldBe(0m);
        refund.ChargePaymentId.ShouldBeNull();
        order.Status.ShouldBe(OrderStatus.Refunded);
        order.Tickets.ShouldAllBe(t => t.Status == TicketStatus.Void);
    }
}
