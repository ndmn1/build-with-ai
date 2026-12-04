namespace Acme.Ticketing.Application.Identity;

/// <summary>
/// The named permissions operations require (SEC-02, FR-111, FR-220). Each is also the name of the authorization
/// policy that checks it. New operations reuse these or add a constant here.
/// </summary>
public static class Permissions
{
    public const string EventsRead = "events:read";

    public const string EventsWrite = "events:write";

    public const string AuditRead = "audit:read";

    public const string VenuesRead = "venues:read";

    public const string VenuesWrite = "venues:write";

    public const string TicketTypesRead = "ticket-types:read";

    public const string TicketTypesWrite = "ticket-types:write";

    /// <summary>Place, pay, cancel and see one's own orders (<c>/api/v1/me/orders</c>).</summary>
    public const string OrdersBuy = "orders:buy";

    /// <summary>See the organizer's orders (<c>/api/v1/orders</c>).</summary>
    public const string OrdersRead = "orders:read";

    /// <summary>Refund the organizer's paid orders.</summary>
    public const string OrdersRefund = "orders:refund";

    public static IReadOnlyList<string> All { get; } =
        [EventsRead, EventsWrite, AuditRead, VenuesRead, VenuesWrite, TicketTypesRead, TicketTypesWrite, OrdersBuy, OrdersRead, OrdersRefund];
}
