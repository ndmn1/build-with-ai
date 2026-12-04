using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Orders;
using static Acme.Ticketing.UnitTests.Domain.Orders.OrderTestData;

namespace Acme.Ticketing.UnitTests.Domain.Orders;

/// <summary>data-model.md "State transitions" <c>Cancel</c> and <c>Expire</c> (T059).</summary>
public sealed class OrderCancelExpireTests
{
    [Fact]
    public void Cancelling_an_order_awaiting_payment_stores_cancelled_and_raises_one_entry()
    {
        var (order, _) = Awaiting();
        Clear(order);

        order.Cancel(Now.AddMinutes(1));

        order.Status.ShouldBe(OrderStatus.Cancelled);
        order.CancelledAt.ShouldBe(Now.AddMinutes(1));
        order.HoldsTickets(Now.AddMinutes(1)).ShouldBeFalse();
        var entry = AuditOf(order).ShouldHaveSingleItem();
        entry.Action.ShouldBe("order.cancelled");
        entry.BySystem.ShouldBeFalse();
        entry.Changes.ShouldBe(
        [
            new Acme.Ticketing.Domain.Audit.AuditChange("status", "awaitingPayment", "cancelled"),
            new Acme.Ticketing.Domain.Audit.AuditChange("amount", null, order.Total.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new Acme.Ticketing.Domain.Audit.AuditChange("currency", null, order.Currency),
        ]);
    }

    [Fact]
    public void Only_orders_awaiting_payment_can_be_cancelled()
    {
        var (cancelled, _) = Awaiting();
        cancelled.Cancel(Now);
        var (expired, _) = Awaiting();
        var paid = Paid();
        var owner = NewEvent();
        var free = Place(owner, [new OrderLineRequest(AddType(owner, price: 0m).Id, 1)]);

        foreach (var (order, at) in new[] { (cancelled, Now), (expired, expired.HoldExpiresAt!.Value), (paid, Now), (free, Now) })
        {
            var error = Should.Throw<DomainValidationException>(() => order.Cancel(at));
            error.Field.ShouldBe("orderId");
            error.Message.ShouldBe("Only orders awaiting payment can be cancelled.");
        }
    }

    [Fact]
    public void Cancelling_while_a_payment_is_in_flight_is_a_conflict()
    {
        var (order, _) = Awaiting();
        order.StartPayment("pay-1", Now.AddMinutes(1), GraceMinutes, MaxDeclines);

        Should.Throw<DomainConflictException>(() => order.Cancel(Now.AddMinutes(2))).Message.ShouldBe("A payment for this order is in progress.");
        order.Status.ShouldBe(OrderStatus.AwaitingPayment);
    }

    [Fact]
    public void Expiring_stores_the_hold_end_as_the_expiry_time_with_a_system_entry()
    {
        var (order, _) = Awaiting();
        Clear(order);

        order.Expire(order.HoldExpiresAt!.Value.AddHours(2));

        order.Status.ShouldBe(OrderStatus.Expired);
        order.ExpiredAt.ShouldBe(order.HoldExpiresAt);
        var entry = AuditOf(order).ShouldHaveSingleItem();
        entry.Action.ShouldBe("order.expired");
        entry.BySystem.ShouldBeTrue();
        entry.Changes.ShouldBe(
        [
            new Acme.Ticketing.Domain.Audit.AuditChange("status", "awaitingPayment", "expired"),
            new Acme.Ticketing.Domain.Audit.AuditChange("amount", null, order.Total.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new Acme.Ticketing.Domain.Audit.AuditChange("currency", null, order.Currency),
        ]);
    }

    [Fact]
    public void An_order_kept_by_a_grace_period_expires_at_the_grace_end()
    {
        var (order, _) = Awaiting();
        var charge = order.StartPayment("pay-1", Now.AddMinutes(14), GraceMinutes, MaxDeclines);
        order.MarkPaymentUnknown(charge.Id, Now.AddMinutes(14));
        var grace = order.PaymentGraceEndsAt!.Value;

        order.ExpireIfDue(grace).ShouldBeTrue();

        order.ExpiredAt.ShouldBe(grace);
    }

    [Fact]
    public void Expiry_is_refused_before_the_hold_end_and_for_another_status()
    {
        var (order, _) = Awaiting();

        Should.Throw<InvalidOperationException>(() => order.Expire(Now.AddMinutes(1)));
        order.ExpireIfDue(Now.AddMinutes(1)).ShouldBeFalse();
        Should.Throw<InvalidOperationException>(() => Paid().Expire(Now.AddDays(1)));
        order.Expire(order.HoldExpiresAt!.Value);
        order.ExpireIfDue(order.HoldExpiresAt!.Value.AddDays(1)).ShouldBeFalse();
    }
}
