using Acme.Ticketing.Domain.Orders;

namespace Acme.Ticketing.Application.Orders;

/// <summary>Input for the attendee's own list: one page of the current attendee's orders, newest first.</summary>
public sealed record ListMyOrdersQuery(string AttendeeId, int Page, int PageSize);

/// <summary>The allow-listed sort fields for the organizer's order list (API-09, FR-319).</summary>
public enum OrderSortField
{
    PlacedAt,
    Total,
}

/// <summary>
/// Input for the organizer's order list: one page, optional filters and one sort field, tie-broken by ID in the same
/// direction (contracts/orders-api.md "List"). <c>Status</c> is the effective status; <c>BuyerEmail</c> is matched exactly,
/// ignoring case; the placed range is half-open.
/// </summary>
public sealed record ListOrdersQuery(
    int Page,
    int PageSize,
    Guid? EventId = null,
    Guid? TicketTypeId = null,
    OrderStatus? Status = null,
    string? BuyerEmail = null,
    DateTimeOffset? PlacedFrom = null,
    DateTimeOffset? PlacedTo = null,
    OrderSortField SortField = OrderSortField.PlacedAt,
    bool SortDescending = true);
