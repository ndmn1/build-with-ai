namespace Acme.Ticketing.Application.Caching;

/// <summary>
/// A ticket type as kept in the cache: every property of <c>TicketTypeResponse</c> except the three live figures sold, held and
/// available (data-model.md, research R102). The decorator adds those from the database on every read.
/// </summary>
public sealed record CachedTicketType(
    Guid Id,
    Guid EventId,
    string Name,
    string? Description,
    decimal Price,
    string Currency,
    int Quantity,
    DateTimeOffset? SalesStartsAt,
    DateTimeOffset? SalesEndsAt,
    long Version,
    DateTimeOffset CreatedAt,
    string CreatedBy,
    DateTimeOffset UpdatedAt,
    string UpdatedBy);

/// <summary>One kept page of an event's ticket types. <see cref="TicketsOffered"/> changes only when a ticket type is written, so it is not live.</summary>
public sealed record CachedTicketTypePage(IReadOnlyList<CachedTicketType> Items, int Page, int PageSize, int TotalCount, long TicketsOffered);
