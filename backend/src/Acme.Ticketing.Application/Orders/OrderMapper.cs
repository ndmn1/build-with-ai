using Acme.Ticketing.Domain.Orders;
using Riok.Mapperly.Abstractions;

namespace Acme.Ticketing.Application.Orders;

/// <summary>
/// Entity → response mapping (A03, API-08). Lines and payment attempts map with Mapperly; the order itself needs the
/// time (its status is the effective status at <c>now</c>) and its event's title, so its root mapping is written out. No
/// mapping ever includes the organizer.
/// </summary>
[Mapper]
public static partial class OrderMapper
{
    public static OrderResponse ToResponse(this OrderDetail detail, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(detail);
        var order = detail.Order;
        return new OrderResponse(
            order.Id,
            order.EventId,
            detail.EventTitle,
            OrderEnumText.ToApi(order.EffectiveStatus(now)),
            order.Currency,
            order.Total,
            order.TicketCount,
            order.BuyerName,
            order.BuyerEmail,
            order.PlacedAt,
            order.HoldExpiresAt,
            order.PaidAt,
            order.CancelledAt,
            order.ExpiredAt,
            order.RefundedAt,
            LinesOf(order),
            order.LatestCharge is { } charge ? ToPaymentResponse(charge) : null,
            order.DeclinedPaymentCount,
            TicketsOf(order),
            order.Version,
            order.CreatedAt,
            order.UpdatedAt);
    }

    public static AdminOrderResponse ToAdminResponse(this OrderDetail detail, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(detail);
        var order = detail.Order;
        return new AdminOrderResponse(
            order.Id,
            order.EventId,
            detail.EventTitle,
            OrderEnumText.ToApi(order.EffectiveStatus(now)),
            order.Currency,
            order.Total,
            order.TicketCount,
            order.BuyerName,
            order.BuyerEmail,
            order.PlacedAt,
            order.HoldExpiresAt,
            order.PaidAt,
            order.CancelledAt,
            order.ExpiredAt,
            order.RefundedAt,
            LinesOf(order),
            order.LatestCharge is { } charge ? ToPaymentResponse(charge) : null,
            order.DeclinedPaymentCount,
            TicketsOf(order),
            order.AttendeeId,
            [.. order.Payments.OrderBy(p => p.AttemptedAt).ThenBy(p => p.Id).Select(ToAdminPaymentResponse)],
            order.Version,
            order.CreatedAt,
            order.CreatedBy,
            order.UpdatedAt,
            order.UpdatedBy);
    }

    public static OrderSummaryResponse ToResponse(this OrderSummary summary, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(summary);
        return new OrderSummaryResponse(
            summary.Id,
            summary.EventId,
            summary.EventTitle,
            OrderEnumText.ToApi(EffectiveStatus(summary, now)),
            summary.Currency,
            summary.Total,
            summary.TicketCount,
            summary.PlacedAt,
            summary.HoldExpiresAt);
    }

    public static AdminOrderSummaryResponse ToAdminResponse(this OrderSummary summary, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(summary);
        return new AdminOrderSummaryResponse(
            summary.Id,
            summary.EventId,
            summary.EventTitle,
            OrderEnumText.ToApi(EffectiveStatus(summary, now)),
            summary.Currency,
            summary.Total,
            summary.TicketCount,
            summary.PlacedAt,
            summary.HoldExpiresAt,
            summary.BuyerName,
            summary.BuyerEmail);
    }

    [MapperIgnoreSource(nameof(OrderLine.Id))]
    [MapperIgnoreSource(nameof(OrderLine.TenantId))]
    [MapperIgnoreSource(nameof(OrderLine.OrderId))]
    [MapperIgnoreSource(nameof(OrderLine.Version))]
    [MapperIgnoreSource(nameof(OrderLine.CreatedAt))]
    [MapperIgnoreSource(nameof(OrderLine.CreatedBy))]
    [MapperIgnoreSource(nameof(OrderLine.UpdatedAt))]
    [MapperIgnoreSource(nameof(OrderLine.UpdatedBy))]
    public static partial OrderLineResponse ToResponse(this OrderLine source);

    [MapperIgnoreSource(nameof(Payment.TenantId))]
    [MapperIgnoreSource(nameof(Payment.OrderId))]
    [MapperIgnoreSource(nameof(Payment.ProviderKey))]
    [MapperIgnoreSource(nameof(Payment.RequestKey))]
    [MapperIgnoreSource(nameof(Payment.ChargePaymentId))]
    [MapperIgnoreSource(nameof(Payment.IsInFlight))]
    [MapperIgnoreSource(nameof(Payment.IsReversal))]
    [MapperIgnoreSource(nameof(Payment.Version))]
    [MapperIgnoreSource(nameof(Payment.CreatedAt))]
    [MapperIgnoreSource(nameof(Payment.CreatedBy))]
    [MapperIgnoreSource(nameof(Payment.UpdatedAt))]
    [MapperIgnoreSource(nameof(Payment.UpdatedBy))]
    public static partial AdminPaymentResponse ToAdminPaymentResponse(this Payment source);

    [MapperIgnoreSource(nameof(Payment.Id))]
    [MapperIgnoreSource(nameof(Payment.TenantId))]
    [MapperIgnoreSource(nameof(Payment.OrderId))]
    [MapperIgnoreSource(nameof(Payment.Kind))]
    [MapperIgnoreSource(nameof(Payment.ProviderReference))]
    [MapperIgnoreSource(nameof(Payment.ProviderKey))]
    [MapperIgnoreSource(nameof(Payment.RequestKey))]
    [MapperIgnoreSource(nameof(Payment.CompletedAt))]
    [MapperIgnoreSource(nameof(Payment.ChargePaymentId))]
    [MapperIgnoreSource(nameof(Payment.IsInFlight))]
    [MapperIgnoreSource(nameof(Payment.IsReversal))]
    [MapperIgnoreSource(nameof(Payment.Version))]
    [MapperIgnoreSource(nameof(Payment.CreatedAt))]
    [MapperIgnoreSource(nameof(Payment.CreatedBy))]
    [MapperIgnoreSource(nameof(Payment.UpdatedAt))]
    [MapperIgnoreSource(nameof(Payment.UpdatedBy))]
    public static partial OrderPaymentResponse ToPaymentResponse(this Payment source);

    /// <summary>The same rule as <see cref="Order.EffectiveStatus"/>, for a list item read without the entity.</summary>
    public static OrderStatus EffectiveStatus(OrderSummary summary, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(summary);
        return summary.Status == OrderStatus.AwaitingPayment
            && summary.HoldExpiresAt is { } hold && hold <= now
            && (summary.PaymentGraceEndsAt is null || summary.PaymentGraceEndsAt <= now)
            ? OrderStatus.Expired
            : summary.Status;
    }

    private static string KindText(PaymentKind kind) => OrderEnumText.ToText(kind);

    private static string OutcomeText(PaymentOutcome outcome) => OrderEnumText.ToText(outcome);

    private static List<OrderLineResponse> LinesOf(Order order) =>
        [.. order.Lines.OrderBy(l => l.Id).Select(ToResponse)];

    private static List<TicketResponse> TicketsOf(Order order)
    {
        var typeByLine = order.Lines.ToDictionary(l => l.Id, l => l.TicketTypeId);
        return
        [
            .. order.Tickets
                .OrderBy(t => t.Id)
                .Select(t => new TicketResponse(t.Id, t.Code, typeByLine.GetValueOrDefault(t.OrderLineId), OrderEnumText.ToText(t.Status))),
        ];
    }
}
