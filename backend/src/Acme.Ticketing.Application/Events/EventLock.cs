namespace Acme.Ticketing.Application.Events;

/// <summary>
/// An event row locked for change (<see cref="IEventRepository.LockAsync"/>). <paramref name="VenueId"/> is the locked
/// row's venue, which must be locked next, before anything is loaded (research R40).
/// </summary>
public sealed record EventLock(Guid? VenueId);
