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

    /// <summary>Check an attendee in at the door (<c>POST /api/v1/events/{eventId}/check-ins</c>).</summary>
    public const string CheckInsWrite = "check-ins:write";

    /// <summary>See an event's check-ins and attendance.</summary>
    public const string CheckInsRead = "check-ins:read";

    /// <summary>
    /// The policy of the ticket lookup: it accepts either <see cref="CheckInsWrite"/> or <see cref="CheckInsRead"/>. A policy
    /// name only, not a permission: it is not in <see cref="All"/> or in the role table (feature 006 research R87).
    /// </summary>
    public const string CheckInsLookup = "check-ins:lookup";

    /// <summary>See the organizer's notification settings, alert preferences and message log (feature 012).</summary>
    public const string NotificationsRead = "notifications:read";

    /// <summary>Change the notification settings and alert preferences, queue test messages and retry failed ones (feature 012).</summary>
    public const string NotificationsManage = "notifications:manage";

    public static IReadOnlyList<string> All { get; } =
        [EventsRead, EventsWrite, AuditRead, VenuesRead, VenuesWrite, TicketTypesRead, TicketTypesWrite, OrdersBuy, OrdersRead, OrdersRefund, CheckInsWrite, CheckInsRead, NotificationsRead, NotificationsManage];
}
