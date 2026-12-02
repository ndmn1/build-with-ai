namespace Acme.Ticketing.Application.TicketTypes;

/// <summary>The allow-listed sort fields for the ticket type list (API-09, FR-218).</summary>
public enum TicketTypeSortField
{
    Price,
    Name,
    SalesStartsAt,
    CreatedAt,
}

/// <summary>
/// Input for <see cref="ITicketTypeService.ListAsync"/>: one page of one event's ticket types and one sort field.
/// Every order is tie-broken by ID ascending; ticket types without a sales start come last ascending and first
/// descending.
/// </summary>
public sealed record ListTicketTypesQuery(
    Guid EventId,
    int Page,
    int PageSize,
    TicketTypeSortField SortField,
    bool SortDescending);
