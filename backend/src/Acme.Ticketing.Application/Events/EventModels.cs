namespace Acme.Ticketing.Application.Events;

/// <summary>Input for <see cref="IEventService.CreateAsync"/>. <c>VenueId</c> is optional (FR-208).</summary>
public sealed record CreateEventCommand(string Title, string? Description, DateTimeOffset StartsAt, DateTimeOffset EndsAt, Guid? VenueId = null);

/// <summary>
/// Input for <see cref="IEventService.UpdateAsync"/>: a full replace guarded by the version the caller
/// last saw (research R7). A <see langword="null"/> <c>VenueId</c> removes the venue.
/// </summary>
public sealed record UpdateEventCommand(
    Guid Id,
    string Title,
    string? Description,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    long Version,
    Guid? VenueId = null);

/// <summary>
/// An event as returned by the API. It never contains the owning organizer or the deletion fields
/// (FR-029, API-08). <c>Venue</c> is <see langword="null"/> when the event has no venue (FR-209).
/// </summary>
public sealed record EventResponse(
    Guid Id,
    string Title,
    string? Description,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    EventVenueResponse? Venue,
    long Version,
    DateTimeOffset CreatedAt,
    string CreatedBy,
    DateTimeOffset UpdatedAt,
    string UpdatedBy);

/// <summary>The venue of an event, as shown in <see cref="EventResponse"/>.</summary>
public sealed record EventVenueResponse(Guid Id, string Name);
