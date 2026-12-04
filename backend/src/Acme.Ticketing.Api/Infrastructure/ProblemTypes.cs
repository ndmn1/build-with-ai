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
}
