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
/// currency's number of decimal places (research R43).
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
    string UpdatedBy);
