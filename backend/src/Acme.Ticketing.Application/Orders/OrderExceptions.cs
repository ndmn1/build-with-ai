namespace Acme.Ticketing.Application.Orders;

/// <summary>The provider declined the charge (402 <c>payment-declined</c>); the order keeps waiting for payment.</summary>
public sealed class PaymentDeclinedException : Exception
{
    public PaymentDeclinedException(string declineReason, int declinedPaymentCount, DateTimeOffset? holdExpiresAt)
        : base("The payment was declined.")
    {
        DeclineReason = declineReason;
        DeclinedPaymentCount = declinedPaymentCount;
        HoldExpiresAt = holdExpiresAt;
    }

    public PaymentDeclinedException()
        : this("The payment was declined.", 0, null)
    {
    }

    public PaymentDeclinedException(string message)
        : this(message, 0, null)
    {
    }

    public PaymentDeclinedException(string message, Exception innerException)
        : base(message, innerException)
    {
        DeclineReason = message;
    }

    public string DeclineReason { get; }

    public int DeclinedPaymentCount { get; }

    public DateTimeOffset? HoldExpiresAt { get; }
}

/// <summary>The provider declined the refund (502 <c>refund-declined</c>); the order stays paid.</summary>
public sealed class RefundDeclinedException : Exception
{
    public RefundDeclinedException()
        : this("The refund was declined.")
    {
    }

    public RefundDeclinedException(string declineReason)
        : base("The refund was declined.")
    {
        DeclineReason = declineReason;
    }

    public RefundDeclinedException(string message, Exception innerException)
        : base(message, innerException)
    {
        DeclineReason = message;
    }

    public string DeclineReason { get; }
}

/// <summary>
/// The provider could not complete the payment or refund now (503 <c>payment-unavailable</c> with <c>Retry-After</c>). A
/// retry with the same <c>Idempotency-Key</c> continues the same attempt, so it never charges or refunds twice.
/// </summary>
public sealed class PaymentUnavailableException : Exception
{
    public const int DefaultRetryAfterSeconds = 5;

    public PaymentUnavailableException()
        : this(DefaultRetryAfterSeconds)
    {
    }

    public PaymentUnavailableException(int retryAfterSeconds)
        : base("The payment could not be completed. Retry with the same Idempotency-Key.")
    {
        RetryAfterSeconds = retryAfterSeconds;
    }

    public PaymentUnavailableException(string message)
        : base(message)
    {
        RetryAfterSeconds = DefaultRetryAfterSeconds;
    }

    public PaymentUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
        RetryAfterSeconds = DefaultRetryAfterSeconds;
    }

    public int RetryAfterSeconds { get; }
}

/// <summary>
/// A new ticket code was already taken (practically impossible with 128 random bits); the placement or payment is
/// retried once with new codes (research R61).
/// </summary>
public sealed class TicketCodeCollisionException : Exception
{
    public TicketCodeCollisionException()
        : base("A generated ticket code is already in use.")
    {
    }

    public TicketCodeCollisionException(string message)
        : base(message)
    {
    }

    public TicketCodeCollisionException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
