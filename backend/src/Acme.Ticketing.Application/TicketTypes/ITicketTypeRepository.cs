using Acme.Ticketing.Domain.TicketTypes;

namespace Acme.Ticketing.Application.TicketTypes;

/// <summary>
/// Reads of <see cref="TicketType"/>, scoped to the current organizer. Ticket types are written only through their
/// event (<see cref="Domain.Events.Event"/>, research R39), so there is no add or remove here.
/// </summary>
public interface ITicketTypeRepository
{
    /// <summary>Ticket type <paramref name="id"/> of event <paramref name="eventId"/>, untracked, or <see langword="null"/>.</summary>
    Task<TicketType?> GetAsync(Guid eventId, Guid id, CancellationToken cancellationToken);

    /// <summary>
    /// One sorted page of the event's ticket types, the total number of them and the tickets they offer altogether
    /// (summed quantity, independent of the page).
    /// </summary>
    Task<(IReadOnlyList<TicketType> Items, int TotalCount, long TicketsOffered)> SearchAsync(
        ListTicketTypesQuery query,
        CancellationToken cancellationToken);

    /// <summary>
    /// Marks this one tracked ticket type as changed, so an update that changes no value still gets a new version and
    /// an audit record with an empty change list (spec edge case "An update that changes nothing").
    /// </summary>
    void MarkUpdated(TicketType ticketType);

    /// <summary>
    /// Locks the current organizer's ticket types <paramref name="ids"/> <c>FOR UPDATE</c> in ascending ID order, so two
    /// purchases of overlapping ticket types can't deadlock, and returns the IDs found. A foreign or unknown ID is not
    /// locked. Must run inside a transaction, after the event lock (feature 004 research R55).
    /// </summary>
    Task<IReadOnlyList<Guid>> LockAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);
}
