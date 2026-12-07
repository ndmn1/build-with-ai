namespace Acme.Ticketing.Domain.DomainEvents;

/// <summary>The seven event type strings of contracts/events.md and data-model.md "Domain events".</summary>
public static class DomainEventTypes
{
    public const string TicketPurchased = "ticket.purchased";

    public const string OrderPaid = "order.paid";

    public const string OrderCancelled = "order.cancelled";

    public const string OrderRefunded = "order.refunded";

    public const string OrderExpired = "order.expired";

    public const string CheckInAdmitted = "checkin.admitted";

    public const string EventChanged = "event.changed";
}
