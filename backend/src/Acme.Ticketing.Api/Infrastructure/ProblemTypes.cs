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
}
