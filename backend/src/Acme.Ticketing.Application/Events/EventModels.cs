namespace Acme.Ticketing.Application.Events;

/// <summary>Input for <see cref="IEventService.CreateAsync"/>.</summary>
public sealed record CreateEventCommand(string Title, string? Description, DateTimeOffset StartsAt, DateTimeOffset EndsAt);

/// <summary>
/// Input for <see cref="IEventService.UpdateAsync"/>: a full replace guarded by the version the caller
/// last saw (research R7).
/// </summary>
public sealed record UpdateEventCommand(Guid Id, string Title, string? Description, DateTimeOffset StartsAt, DateTimeOffset EndsAt, long Version);

/// <summary>
/// An event as returned by the API. It never contains the owning organizer or the deletion fields
/// (FR-029, API-08).
/// </summary>
public sealed record EventResponse(
    Guid Id,
    string Title,
    string? Description,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    long Version,
    DateTimeOffset CreatedAt,
    string CreatedBy,
    DateTimeOffset UpdatedAt,
    string UpdatedBy);
