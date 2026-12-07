using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.DomainEvents;
using Acme.Ticketing.Domain.Orders;
using static Acme.Ticketing.UnitTests.Domain.Orders.OrderTestData;

namespace Acme.Ticketing.UnitTests.Domain.DomainEvents;

/// <summary>Research R113 table and contracts/events.md "Raising rules": the order raises one event per real transition.</summary>
public sealed class OrderDomainEventsTests
{
    private static IReadOnlyList<DomainEvent> EventsOf(Order order) => ((IRaisesDomainEvents)order).PendingDomainEvents;

    private static void ClearEvents(Order order) => ((IRaisesDomainEvents)order).ClearPendingDomainEvents();

    private static void ShouldBeOrderEvent(DomainEvent raised, string type, Order order)
    {
        raised.Type.ShouldBe(type);
        var orderEvent = raised.ShouldBeAssignableTo<OrderDomainEvent>().ShouldNotBeNull();
        orderEvent.OrderId.ShouldBe(order.Id);
        orderEvent.EventId.ShouldBe(order.EventId);
        orderEvent.TicketTypes.Select(t => (t.TicketTypeId, t.Quantity))
            .ShouldBe(order.Lines.Select(l => (l.TicketTypeId!.Value, l.Quantity)));
    }

    [Fact]
    public void Place_raises_one_ticket_purchased_with_the_ticket_types_and_quantities()
    {
        var owner = NewEvent();
        var general = AddType(owner, "General");
        var vip = AddType(owner, "VIP", price: 80m);

        var order = Place(owner, [new OrderLineRequest(general.Id, 3), new OrderLineRequest(vip.Id, 1)]);

        var raised = EventsOf(order).ShouldHaveSingleItem();
        raised.ShouldBeOfType<TicketPurchased>();
        ShouldBeOrderEvent(raised, "ticket.purchased", order);
        raised.OccurredAt.ShouldBe(Now);
        ((TicketPurchased)raised).TicketTypes.Count.ShouldBe(2);
    }

    [Fact]
    public void Place_of_a_free_order_raises_purchased_and_paid_because_it_is_paid_at_once()
    {
        var owner = NewEvent();
        var free = AddType(owner, "Free", price: 0m);

        var order = Place(owner, [new OrderLineRequest(free.Id, 2)]);

        EventsOf(order).Select(e => e.Type).ShouldBe(["ticket.purchased", "order.paid"]);
    }

    [Fact]
    public void CompletePayment_raises_one_order_paid()
    {
        var (order, _) = Awaiting();
        ClearEvents(order);
        var charge = order.StartPayment("pay-1", Now.AddMinutes(1), GraceMinutes, MaxDeclines);
        EventsOf(order).ShouldBeEmpty();

        order.CompletePayment(charge.Id, "ch_1", Now.AddMinutes(2), NextCode);

        var raised = EventsOf(order).ShouldHaveSingleItem();
        raised.ShouldBeOfType<OrderPaid>();
        ShouldBeOrderEvent(raised, "order.paid", order);
        raised.OccurredAt.ShouldBe(Now.AddMinutes(2));
    }

    [Fact]
    public void A_declined_rejected_or_unknown_payment_raises_nothing()
    {
        var (order, _) = Awaiting();
        ClearEvents(order);

        var declined = order.StartPayment("pay-1", Now.AddMinutes(1), GraceMinutes, MaxDeclines);
        order.DeclinePayment(declined.Id, "card declined", Now.AddMinutes(1));
        var rejected = order.StartPayment("pay-2", Now.AddMinutes(2), GraceMinutes, MaxDeclines);
        order.RejectPayment(rejected.Id, "bad token", Now.AddMinutes(2));
        var unknown = order.StartPayment("pay-3", Now.AddMinutes(3), GraceMinutes, MaxDeclines);
        order.MarkPaymentUnknown(unknown.Id, Now.AddMinutes(3));

        EventsOf(order).ShouldBeEmpty();
    }

    [Fact]
    public void A_reversed_late_charge_raises_only_the_expiry_and_a_completed_reversal_nothing_more()
    {
        var (order, _) = Awaiting();
        var charge = order.StartPayment("pay-1", Now.AddMinutes(1), GraceMinutes, MaxDeclines);
        ClearEvents(order);
        var late = order.PaymentGraceEndsAt!.Value.AddMinutes(1);

        var reversal = order.ReverseLateCharge(charge.Id, "ch_late", late);
        order.CompleteReversal(reversal.Id, "re_1", late);

        var raised = EventsOf(order).ShouldHaveSingleItem();
        raised.ShouldBeOfType<OrderExpired>();
        order.Tickets.ShouldBeEmpty();
    }

    [Fact]
    public void Cancel_raises_one_order_cancelled_and_a_second_cancel_none()
    {
        var (order, _) = Awaiting();
        ClearEvents(order);

        order.Cancel(Now.AddMinutes(2));

        var raised = EventsOf(order).ShouldHaveSingleItem();
        raised.ShouldBeOfType<OrderCancelled>();
        ShouldBeOrderEvent(raised, "order.cancelled", order);

        ClearEvents(order);
        Should.Throw<DomainValidationException>(() => order.Cancel(Now.AddMinutes(3)));
        EventsOf(order).ShouldBeEmpty();
    }

    [Fact]
    public void CompleteRefund_raises_one_order_refunded()
    {
        var order = Paid();
        ClearEvents(order);
        var refund = order.StartRefund("refund-1", Now.AddMinutes(5));
        EventsOf(order).ShouldBeEmpty();

        order.CompleteRefund(refund.Id, "re_1", Now.AddMinutes(6));

        var raised = EventsOf(order).ShouldHaveSingleItem();
        raised.ShouldBeOfType<OrderRefunded>();
        ShouldBeOrderEvent(raised, "order.refunded", order);
    }

    [Fact]
    public void A_declined_refund_raises_nothing()
    {
        var order = Paid();
        ClearEvents(order);
        var refund = order.StartRefund("refund-1", Now.AddMinutes(5));

        order.FailRefund(refund.Id, "declined", Now.AddMinutes(6));

        EventsOf(order).ShouldBeEmpty();
    }

    [Fact]
    public void Expire_raises_one_order_expired_and_a_repeat_raises_none()
    {
        var (order, _) = Awaiting();
        ClearEvents(order);

        order.Expire(order.HoldExpiresAt!.Value.AddMinutes(1));

        var raised = EventsOf(order).ShouldHaveSingleItem();
        raised.ShouldBeOfType<OrderExpired>();
        ShouldBeOrderEvent(raised, "order.expired", order);

        ClearEvents(order);
        Should.Throw<InvalidOperationException>(() => order.Expire(Now.AddDays(1)));
        order.ExpireIfDue(Now.AddDays(1)).ShouldBeFalse();
        EventsOf(order).ShouldBeEmpty();
    }

    [Fact]
    public void ExpireIfDue_raises_one_order_expired_only_when_due()
    {
        var (order, _) = Awaiting();
        ClearEvents(order);

        order.ExpireIfDue(Now.AddMinutes(1)).ShouldBeFalse();
        EventsOf(order).ShouldBeEmpty();

        order.ExpireIfDue(order.HoldExpiresAt!.Value).ShouldBeTrue();
        EventsOf(order).ShouldHaveSingleItem().ShouldBeOfType<OrderExpired>();

        ClearEvents(order);
        order.ExpireIfDue(Now.AddDays(1)).ShouldBeFalse();
        EventsOf(order).ShouldBeEmpty();
    }

    [Fact]
    public void ClearPendingDomainEvents_empties_the_list()
    {
        var (order, _) = Awaiting();
        EventsOf(order).ShouldNotBeEmpty();

        ClearEvents(order);

        EventsOf(order).ShouldBeEmpty();
    }

    [Fact]
    public void Raising_events_does_not_change_the_audit_entries()
    {
        var (order, _) = Awaiting();

        AuditOf(order).Select(a => a.Action).ShouldBe(["order.placed"]);
        ClearEvents(order);
        AuditOf(order).Select(a => a.Action).ShouldBe(["order.placed"]);
    }

    [Fact]
    public void No_event_type_has_a_field_for_personal_or_money_data()
    {
        var forbidden = new[] { "name", "email", "phone", "code", "amount", "price", "total", "payment", "provider" };
        var types = typeof(DomainEvent).Assembly.GetTypes()
            .Where(t => typeof(DomainEvent).IsAssignableFrom(t));

        foreach (var type in types)
        {
            foreach (var property in type.GetProperties())
            {
                forbidden.ShouldNotContain(f => property.Name.Contains(f, StringComparison.OrdinalIgnoreCase), $"{type.Name}.{property.Name}");
            }
        }
    }
}
