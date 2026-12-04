using FluentValidation;

namespace Acme.Ticketing.Api.Contracts.Orders;

/// <summary>
/// Body of <c>POST /api/v1/me/orders/{orderId}/pay</c> (contracts/my-orders-api.md "Pay"). The token is a one-time token the
/// provider issued to the attendee's app: passed through, never stored or logged (FR-315), so <see cref="ToString"/> leaves it out.
/// </summary>
public sealed record PayOrderRequest(string? PaymentToken)
{
    public const int MaxTokenLength = 200;

    public override string ToString() => "PayOrderRequest { PaymentToken = *** }";
}

public sealed class PayOrderRequestValidator : AbstractValidator<PayOrderRequest>
{
    public PayOrderRequestValidator()
    {
        RuleFor(r => r.PaymentToken)
            .Must(token => !string.IsNullOrEmpty(token) && token.Length <= PayOrderRequest.MaxTokenLength)
            .WithMessage($"A payment token of 1 to {PayOrderRequest.MaxTokenLength} characters is required.");
    }
}
