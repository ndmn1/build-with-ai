namespace Acme.Ticketing.Application.TicketTypes;

/// <summary>Input for <see cref="ITicketTypeService.CreateAsync"/>.</summary>
public sealed record CreateTicketTypeCommand(
    Guid EventId,
    string Name,
    string? Description,
    decimal Price,
    string Currency,
    int Quantity,
    DateTimeOffset? SalesStartsAt,
    DateTimeOffset? SalesEndsAt);

/// <summary>Input for <see cref="ITicketTypeService.UpdateAsync"/>: a full replace guarded by the version the caller last saw.</summary>
public sealed record UpdateTicketTypeCommand(
    Guid EventId,
    Guid Id,
    string Name,
    string? Description,
    decimal Price,
    string Currency,
    int Quantity,
    DateTimeOffset? SalesStartsAt,
    DateTimeOffset? SalesEndsAt,
    long Version);

/// <summary>
/// A ticket type as returned by the API. It never contains the owning organizer (API-08). <c>Price</c> has the
/// currency's number of decimal places (research R43). The three ticket counts are computed from orders at read time
/// (feature 004 contracts/catalog-changes.md, research R55).
/// </summary>
public sealed record TicketTypeResponse(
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
    string UpdatedBy)
{
    /// <summary>Admissions of paid orders.</summary>
    public int TicketsSold { get; init; }

    /// <summary>Admissions of orders awaiting payment whose hold (or payment grace period) still runs.</summary>
    public int TicketsHeld { get; init; }

    /// <summary><c>quantity - ticketsSold - ticketsHeld</c>, never below 0 and never above the quantity.</summary>
    public int TicketsAvailable { get; init; }
}
