using Acme.Ticketing.Domain.Common;

namespace Acme.Ticketing.Domain.Orders;

/// <summary>
/// One charge or refund attempt of an order (data-model.md "Payment", FR-315). Never holds card data or the payment
/// token. <see cref="ProviderKey"/> is the idempotency key sent to the payment provider: this row's own ID, so a retry
/// of the same attempt can never create a second charge or refund (research R59). Created and changed only by its
/// <see cref="Order"/>.
/// </summary>
public sealed class Payment : Entity, ITenantOwned
{
    public const int ProviderReferenceMaxLength = 100;

    public const int ProviderKeyMaxLength = 100;

    public const int RequestKeyMaxLength = 100;

    public const int DeclineReasonMaxLength = 200;

    /// <summary>The fixed reason of a charge attempt the provider has no record of (data-model.md "Resolution").</summary>
    public const string NoChargeReason = "no charge";

    /// <summary>The fixed reason of a refund or reversal attempt the provider has no record of.</summary>
    public const string NoRefundReason = "no refund";

    private Payment()
    {
    }

    public Guid TenantId { get; private set; }

    public Guid OrderId { get; private set; }

    public PaymentKind Kind { get; private set; }

    public PaymentOutcome Outcome { get; private set; }

    public decimal Amount { get; private set; }

    public string Currency { get; private set; } = string.Empty;

    public string? ProviderReference { get; private set; }

    public string ProviderKey { get; private set; } = string.Empty;

    /// <summary>The caller's <c>Idempotency-Key</c>; <see langword="null"/> for an automatic reversal.</summary>
    public string? RequestKey { get; private set; }

    public string? DeclineReason { get; private set; }

    public DateTimeOffset AttemptedAt { get; private set; }

    public DateTimeOffset? CompletedAt { get; private set; }

    /// <summary>For a refund: the charge it pays back.</summary>
    public Guid? ChargePaymentId { get; private set; }

    /// <summary>Pending or unknown: the provider may have acted, so nothing else may start until it is resolved.</summary>
    public bool IsInFlight => Outcome is PaymentOutcome.Pending or PaymentOutcome.Unknown;

    /// <summary>An automatic refund of a charge confirmed only after its order expired (research R59).</summary>
    public bool IsReversal => Kind == PaymentKind.Refund && RequestKey is null;

    internal static Payment Create(
        Guid orderId,
        PaymentKind kind,
        decimal amount,
        string currency,
        string? requestKey,
        Guid? chargePaymentId,
        DateTimeOffset now)
    {
        var payment = new Payment
        {
            OrderId = orderId,
            Kind = kind,
            Outcome = PaymentOutcome.Pending,
            Amount = amount,
            Currency = currency,
            RequestKey = requestKey,
            ChargePaymentId = chargePaymentId,
            AttemptedAt = UtcMicroseconds(now),
        };
        payment.ProviderKey = payment.Id.ToString();
        return payment;
    }

    internal void Succeed(string? providerReference, DateTimeOffset now)
    {
        EnsureInFlight();
        Outcome = PaymentOutcome.Succeeded;
        ProviderReference = Cut(providerReference, ProviderReferenceMaxLength) ?? ProviderReference;
        DeclineReason = null;
        CompletedAt = UtcMicroseconds(now);
    }

    internal void Decline(string? reason, DateTimeOffset now)
    {
        EnsureInFlight();
        Outcome = PaymentOutcome.Declined;
        DeclineReason = Cut(reason, DeclineReasonMaxLength);
        CompletedAt = UtcMicroseconds(now);
    }

    internal void Fail(string? reason, DateTimeOffset now)
    {
        EnsureInFlight();
        Outcome = PaymentOutcome.Failed;
        DeclineReason = Cut(reason, DeclineReasonMaxLength);
        CompletedAt = UtcMicroseconds(now);
    }

    internal void MarkUnknown()
    {
        if (Outcome != PaymentOutcome.Pending)
        {
            throw new InvalidOperationException($"Only a pending payment attempt can become unknown; this one is {Outcome}.");
        }

        Outcome = PaymentOutcome.Unknown;
    }

    /// <summary>Back to pending with the same <see cref="ProviderKey"/>, after the provider confirmed it has no record of it.</summary>
    internal void Restart(DateTimeOffset now)
    {
        Outcome = PaymentOutcome.Pending;
        AttemptedAt = UtcMicroseconds(now);
        CompletedAt = null;
        DeclineReason = null;
    }

    /// <summary>The provider confirmed it has no record of this attempt (<paramref name="reason"/> is <see cref="NoChargeReason"/> or <see cref="NoRefundReason"/>).</summary>
    public bool WasNotFound(string reason) =>
        Outcome == PaymentOutcome.Failed && string.Equals(DeclineReason, reason, StringComparison.Ordinal);

    private void EnsureInFlight()
    {
        if (!IsInFlight)
        {
            throw new InvalidOperationException($"The payment attempt is already {Outcome}.");
        }
    }

    private static string? Cut(string? value, int maxLength)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        return trimmed.Length > maxLength ? trimmed[..maxLength] : trimmed;
    }
}
