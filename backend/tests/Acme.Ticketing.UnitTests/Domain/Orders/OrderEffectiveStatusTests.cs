using Acme.Ticketing.Domain.Orders;
using static Acme.Ticketing.UnitTests.Domain.Orders.OrderTestData;

namespace Acme.Ticketing.UnitTests.Domain.Orders;

/// <summary>data-model.md "Effective status", FR-306 (T022).</summary>
public sealed class OrderEffectiveStatusTests
{
    [Fact]
    public void Before_the_hold_end_the_order_awaits_payment_and_holds_its_tickets()
    {
        var (order, _) = Awaiting();
        var justBefore = order.HoldExpiresAt!.Value.AddTicks(-10);

        order.EffectiveStatus(justBefore).ShouldBe(OrderStatus.AwaitingPayment);
        order.HoldsTickets(justBefore).ShouldBeTrue();
        order.SellsTickets.ShouldBeFalse();
    }

    [Fact]
    public void At_and_after_the_hold_end_without_a_grace_period_the_order_is_expired_but_its_stored_status_is_unchanged()
    {
        var (order, _) = Awaiting();
        var hold = order.HoldExpiresAt!.Value;

        order.EffectiveStatus(hold).ShouldBe(OrderStatus.Expired);
        order.EffectiveStatus(hold.AddHours(1)).ShouldBe(OrderStatus.Expired);
        order.HoldsTickets(hold).ShouldBeFalse();
        order.Status.ShouldBe(OrderStatus.AwaitingPayment);
    }

    [Fact]
    public void A_running_grace_period_keeps_the_tickets_held_after_the_hold_end()
    {
        var (order, _) = Awaiting();
        order.StartPayment("pay-1", Now.AddMinutes(14), GraceMinutes, MaxDeclines);
        var hold = order.HoldExpiresAt!.Value;
        var grace = order.PaymentGraceEndsAt!.Value;

        grace.ShouldBe(hold.AddMinutes(GraceMinutes));
        order.EffectiveStatus(hold.AddMinutes(5)).ShouldBe(OrderStatus.AwaitingPayment);
        order.HoldsTickets(hold.AddMinutes(5)).ShouldBeTrue();
        order.EffectiveStatus(grace).ShouldBe(OrderStatus.Expired);
        order.EffectiveStatus(grace.AddSeconds(1)).ShouldBe(OrderStatus.Expired);
    }

    [Fact]
    public void A_grace_period_that_already_ended_does_not_hold_the_tickets()
    {
        var (order, _) = Awaiting();
        var attempt = order.StartPayment("pay-1", Now.AddMinutes(1), GraceMinutes, MaxDeclines);
        order.MarkPaymentUnknown(attempt.Id, Now.AddMinutes(1));

        order.EffectiveStatus(order.PaymentGraceEndsAt!.Value.AddMinutes(1)).ShouldBe(OrderStatus.Expired);
    }

    [Fact]
    public void Only_a_paid_order_sells_tickets_and_other_stored_statuses_hold_none()
    {
        var paid = Paid();
        paid.SellsTickets.ShouldBeTrue();
        paid.HoldsTickets(Now).ShouldBeFalse();
        paid.EffectiveStatus(Now.AddDays(1)).ShouldBe(OrderStatus.Paid);

        var (cancelled, _) = Awaiting();
        cancelled.Cancel(Now.AddMinutes(1));
        cancelled.EffectiveStatus(Now.AddMinutes(1)).ShouldBe(OrderStatus.Cancelled);
        cancelled.HoldsTickets(Now.AddMinutes(1)).ShouldBeFalse();
        cancelled.SellsTickets.ShouldBeFalse();
    }
}
