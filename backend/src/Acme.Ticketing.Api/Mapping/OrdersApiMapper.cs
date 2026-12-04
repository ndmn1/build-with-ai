using Acme.Ticketing.Api.Contracts.Orders;
using Acme.Ticketing.Application.Orders;
using Acme.Ticketing.Domain.Orders;
using Riok.Mapperly.Abstractions;

namespace Acme.Ticketing.Api.Mapping;

/// <summary>
/// Request DTO → command/query mapping (API-08). Runs after validation, so required values are present. The request key is
/// the <c>Idempotency-Key</c> the middleware validated.
/// </summary>
[Mapper(ThrowOnMappingNullMismatch = true)]
public static partial class OrdersApiMapper
{
    public static partial PlaceOrderCommand ToCommand(this PlaceOrderRequest request, string requestKey);

    public static partial PlaceOrderLine ToLine(this PlaceOrderLineRequest request);

    public static PayOrderCommand ToCommand(this PayOrderRequest request, Guid orderId, string requestKey)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new PayOrderCommand(orderId, request.PaymentToken!, requestKey);
    }

    /// <summary>Parses the allow-listed status, sort field and direction.</summary>
    public static ListOrdersQuery ToQuery(this ListOrdersRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        OrderStatus? status = request.Status is { } text && OrderEnumText.TryParseApiStatus(text, out var parsed) ? parsed : null;
        var sortField = string.Equals(request.SortBy, "total", StringComparison.Ordinal) ? OrderSortField.Total : OrderSortField.PlacedAt;
        var descending = !string.Equals(request.SortDirection, "asc", StringComparison.Ordinal);

        return new ListOrdersQuery(
            request.Page,
            request.PageSize,
            request.EventId,
            request.TicketTypeId,
            status,
            string.IsNullOrWhiteSpace(request.BuyerEmail) ? null : request.BuyerEmail.Trim(),
            request.PlacedFrom,
            request.PlacedTo,
            sortField,
            descending);
    }
}
