namespace Acme.Ticketing.Domain.Notifications;

/// <summary>The alert kinds a user can subscribe to (research R121); <c>ticket.purchased</c> and <c>checkin.admitted</c> never produce one.</summary>
public static class AlertKind
{
    public const string OrderPaid = "order-paid";

    public const string OrderCancelled = "order-cancelled";

    public const string OrderRefunded = "order-refunded";

    public const string OrderExpired = "order-expired";

    public const string EventChanged = "event-changed";

    public const string SoldOut = "sold-out";

    public static IReadOnlyList<string> All { get; } = [OrderPaid, OrderCancelled, OrderRefunded, OrderExpired, EventChanged, SoldOut];

    public static bool IsValid(string? kind) => kind is not null && All.Contains(kind);
}
