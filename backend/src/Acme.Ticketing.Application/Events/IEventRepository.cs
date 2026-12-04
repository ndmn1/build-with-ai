using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Domain.Events;

namespace Acme.Ticketing.Application.Events;

/// <summary>
/// Data access for <see cref="Event"/>, scoped to the current organizer. <see cref="IRepository{T}.Update"/> marks only
/// the event itself as changed, never its loaded venue or ticket types (research R39).
/// </summary>
public interface IEventRepository : IRepository<Event>
{
    /// <summary>One filtered, sorted page of events (with their venue) plus the total number of matches.</summary>
    Task<(IReadOnlyList<Event> Items, int TotalCount)> SearchAsync(ListEventsQuery query, CancellationToken cancellationToken);

    /// <summary>
    /// Locks the current organizer's event <paramref name="eventId"/> (not deleted) until the transaction ends and returns
    /// the locked row's venue ID, or <see langword="null"/> (and locks nothing) when there is no such event. Must run inside
    /// <see cref="IUnitOfWork.ExecuteInTransactionAsync(Func{CancellationToken, Task}, CancellationToken)"/>, before anything
    /// about the event is loaded (research R40). <paramref name="forShare"/> takes it <c>FOR SHARE</c> (purchases and payment
    /// starts, which may run side by side); otherwise <c>FOR UPDATE</c> (ticket type writes, event updates and deletes),
    /// which waits for them and blocks them (feature 004 research R55, R62).
    /// </summary>
    Task<EventLock?> LockAsync(Guid eventId, bool forShare, CancellationToken cancellationToken);

    /// <summary>
    /// The event with its venue and ticket types, tracked for change. Call it only after every lock is held, so the
    /// loaded capacity and ticket types are current.
    /// </summary>
    Task<Event?> GetForChangeAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>How many current (not deleted) events take place at <paramref name="venueId"/>.</summary>
    Task<int> CountAtVenueAsync(Guid venueId, CancellationToken cancellationToken);

    /// <summary>
    /// How many current events at <paramref name="venueId"/> offer more tickets (their ticket types' summed quantity)
    /// than <paramref name="capacity"/>.
    /// </summary>
    Task<int> CountOverCapacityAsync(Guid venueId, int capacity, CancellationToken cancellationToken);
}
