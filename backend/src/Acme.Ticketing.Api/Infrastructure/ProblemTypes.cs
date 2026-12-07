namespace Acme.Ticketing.Api.Infrastructure;

/// <summary>
/// The <c>type</c> URIs of the service's own ProblemDetails (contracts/my-orders-api.md, orders-api.md, idempotency.md).
/// Clients branch on these, not on the title or detail text.
/// </summary>
public static class ProblemTypes
{
    public const string Base = "https://api.acme-ticketing.example/problems/";

    public const string NotEnoughTickets = Base + "not-enough-tickets";

    public const string PaymentDeclined = Base + "payment-declined";

    public const string RefundDeclined = Base + "refund-declined";

    public const string PaymentUnavailable = Base + "payment-unavailable";

    public const string IdempotencyKeyReused = Base + "idempotency-key-reused";

    public const string IdempotencyKeyInUse = Base + "idempotency-key-in-use";

    public const string TicketCodeNotRecognized = Base + "ticket-code-not-recognized";

    public const string CheckInNotOpen = Base + "check-in-not-open";

    public const string TicketForDifferentEvent = Base + "ticket-for-different-event";

    public const string TicketAlreadyCheckedIn = Base + "ticket-already-checked-in";

    public const string TicketVoid = Base + "ticket-void";

    /// <summary>409: a notification message that is not <c>failed</c> cannot be retried (feature 012 contracts/notifications-api.md).</summary>
    public const string NotificationNotRetryable = Base + "notification-not-retryable";

    /// <summary>422: a test message was asked for while notifications are off for the organizer.</summary>
    public const string NotificationsOff = Base + "notifications-off";

    /// <summary>503: the live updates hub cannot take a subscriber now (contracts/live-hub.md).</summary>
    public const string LiveUpdatesUnavailable = Base + "live-updates-unavailable";
}
