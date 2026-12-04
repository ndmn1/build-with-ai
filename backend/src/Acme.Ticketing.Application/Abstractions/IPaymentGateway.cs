namespace Acme.Ticketing.Application.Abstractions;

/// <summary>
/// The payment provider (INT-03, research R58; contracts/payment-provider.md). Every mutating call carries the payment
/// attempt's provider key as its idempotency key, so a repeat never creates a second charge or refund. Provider errors
/// never leave the implementation as HTTP exceptions: a refused token is <see cref="GatewayOutcome.Rejected"/>, and a
/// timeout, 5xx, network error or open circuit is <see cref="PaymentProviderUnavailableException"/>.
/// </summary>
public interface IPaymentGateway
{
    Task<GatewayResult> ChargeAsync(ChargeRequest request, CancellationToken cancellationToken);

    /// <summary>The charge made with <paramref name="providerKey"/>, or <see cref="GatewayOutcome.NotFound"/>.</summary>
    Task<GatewayResult> GetChargeAsync(string providerKey, CancellationToken cancellationToken);

    Task<GatewayResult> RefundAsync(RefundRequest request, CancellationToken cancellationToken);

    /// <summary>The refund made with <paramref name="providerKey"/>, or <see cref="GatewayOutcome.NotFound"/>.</summary>
    Task<GatewayResult> GetRefundAsync(string providerKey, CancellationToken cancellationToken);
}

/// <summary>
/// A charge of <paramref name="AmountMinorUnits"/> (<c>7500</c> = 75.00 EUR). The one-time <paramref name="Token"/> is passed
/// through to the provider and never stored or logged, so <see cref="ToString"/> leaves it out (FR-315, research R66).
/// </summary>
public sealed record ChargeRequest(string ProviderKey, long AmountMinorUnits, string Currency, string Token, Guid OrderId)
{
    public override string ToString() =>
        $"ChargeRequest {{ ProviderKey = {ProviderKey}, AmountMinorUnits = {AmountMinorUnits}, Currency = {Currency}, OrderId = {OrderId} }}";
}

/// <summary>A refund of the charge the provider knows as <paramref name="ChargeReference"/>.</summary>
public sealed record RefundRequest(string ProviderKey, string? ChargeReference, long AmountMinorUnits, string Currency, Guid OrderId);

public enum GatewayOutcome
{
    Succeeded,
    Declined,

    /// <summary>The token was invalid, expired or already used; nothing was charged (FR-330).</summary>
    Rejected,

    /// <summary>A lookup found no charge or refund for the key.</summary>
    NotFound,
}

/// <summary>The provider's answer: its reference for the charge or refund, and the reason of a decline or rejection.</summary>
public sealed record GatewayResult(GatewayOutcome Outcome, string? Reference = null, string? Reason = null)
{
    public static GatewayResult Succeeded(string? reference) => new(GatewayOutcome.Succeeded, reference);

    public static GatewayResult Declined(string? reason, string? reference = null) => new(GatewayOutcome.Declined, reference, reason);

    public static GatewayResult Rejected(string? reason) => new(GatewayOutcome.Rejected, null, reason);

    public static GatewayResult NotFound { get; } = new(GatewayOutcome.NotFound);
}

/// <summary>The provider could not be reached or did not answer in time; the outcome of a mutating call is unknown.</summary>
public sealed class PaymentProviderUnavailableException : Exception
{
    public PaymentProviderUnavailableException()
        : base("The payment provider is unavailable.")
    {
    }

    public PaymentProviderUnavailableException(string message)
        : base(message)
    {
    }

    public PaymentProviderUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
