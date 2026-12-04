namespace Acme.Ticketing.Application.Orders;

/// <summary>Input for <see cref="IOrderService.PlaceAsync"/>. <c>RequestKey</c> is the validated <c>Idempotency-Key</c>.</summary>
public sealed record PlaceOrderCommand(Guid EventId, string BuyerName, string BuyerEmail, IReadOnlyList<PlaceOrderLine> Lines, string RequestKey);

/// <summary>One requested line of <see cref="PlaceOrderCommand"/>.</summary>
public sealed record PlaceOrderLine(Guid TicketTypeId, int Quantity);

/// <summary>Input for <see cref="IOrderService.PayAsync"/>. The token is passed to the provider and never stored.</summary>
public sealed record PayOrderCommand(Guid OrderId, string PaymentToken, string RequestKey)
{
    public override string ToString() => $"PayOrderCommand {{ OrderId = {OrderId}, RequestKey = {RequestKey} }}";
}

/// <summary>
/// An order as its attendee sees it (contracts/my-orders-api.md "Resource"). <c>Status</c> is the effective status in
/// camelCase; <c>Payment</c> is the latest charge attempt. No organizer and no card data (API-08, FR-315).
/// </summary>
public sealed record OrderResponse(
    Guid Id,
    Guid EventId,
    string EventTitle,
    string Status,
    string Currency,
    decimal Total,
    int TicketCount,
    string BuyerName,
    string BuyerEmail,
    DateTimeOffset PlacedAt,
    DateTimeOffset? HoldExpiresAt,
    DateTimeOffset? PaidAt,
    DateTimeOffset? CancelledAt,
    DateTimeOffset? ExpiredAt,
    DateTimeOffset? RefundedAt,
    IReadOnlyList<OrderLineResponse> Lines,
    OrderPaymentResponse? Payment,
    int DeclinedPaymentCount,
    IReadOnlyList<TicketResponse> Tickets,
    long Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>
/// An order as organizer users see it (contracts/orders-api.md "Resource"): <see cref="OrderResponse"/> plus the attendee,
/// every payment attempt oldest first, and the actor stamps.
/// </summary>
public sealed record AdminOrderResponse(
    Guid Id,
    Guid EventId,
    string EventTitle,
    string Status,
    string Currency,
    decimal Total,
    int TicketCount,
    string BuyerName,
    string BuyerEmail,
    DateTimeOffset PlacedAt,
    DateTimeOffset? HoldExpiresAt,
    DateTimeOffset? PaidAt,
    DateTimeOffset? CancelledAt,
    DateTimeOffset? ExpiredAt,
    DateTimeOffset? RefundedAt,
    IReadOnlyList<OrderLineResponse> Lines,
    OrderPaymentResponse? Payment,
    int DeclinedPaymentCount,
    IReadOnlyList<TicketResponse> Tickets,
    string AttendeeId,
    IReadOnlyList<AdminPaymentResponse> Payments,
    long Version,
    DateTimeOffset CreatedAt,
    string CreatedBy,
    DateTimeOffset UpdatedAt,
    string UpdatedBy);

/// <summary>One line: <c>TicketTypeId</c> is null once the ticket type was deleted; the name and price stay.</summary>
public sealed record OrderLineResponse(Guid? TicketTypeId, string TicketTypeName, decimal UnitPrice, int Quantity, decimal LineTotal);

/// <summary>The latest charge attempt, as the attendee sees it.</summary>
public sealed record OrderPaymentResponse(string Outcome, decimal Amount, string Currency, string? DeclineReason, DateTimeOffset AttemptedAt);

/// <summary>One charge or refund attempt, as organizer users see it.</summary>
public sealed record AdminPaymentResponse(
    Guid Id,
    string Kind,
    string Outcome,
    decimal Amount,
    string Currency,
    string? ProviderReference,
    string? DeclineReason,
    DateTimeOffset AttemptedAt,
    DateTimeOffset? CompletedAt);

/// <summary>One admission: its code is what the door scans (feature 006).</summary>
public sealed record TicketResponse(Guid Id, string Code, Guid? TicketTypeId, string Status);

/// <summary>An item of the attendee's order list.</summary>
public sealed record OrderSummaryResponse(
    Guid Id,
    Guid EventId,
    string EventTitle,
    string Status,
    string Currency,
    decimal Total,
    int TicketCount,
    DateTimeOffset PlacedAt,
    DateTimeOffset? HoldExpiresAt);

/// <summary>An item of the organizer's order list: <see cref="OrderSummaryResponse"/> plus the buyer.</summary>
public sealed record AdminOrderSummaryResponse(
    Guid Id,
    Guid EventId,
    string EventTitle,
    string Status,
    string Currency,
    decimal Total,
    int TicketCount,
    DateTimeOffset PlacedAt,
    DateTimeOffset? HoldExpiresAt,
    string BuyerName,
    string BuyerEmail);
