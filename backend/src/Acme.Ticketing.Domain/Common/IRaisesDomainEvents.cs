using Acme.Ticketing.Domain.DomainEvents;

namespace Acme.Ticketing.Domain.Common;

/// <summary>
/// An entity whose own methods raise domain events at a real transition (feature 012 research R113). Each method adds a
/// <see cref="DomainEvent"/>; persistence turns every pending event into one outbox row in the same save and then clears
/// them. Mirrors <see cref="IRecordsAuditEvents"/>: implement the members explicitly, so they are neither mapped nor part
/// of any API response, and keep the backing list in a field with no property of its name.
/// </summary>
public interface IRaisesDomainEvents
{
    /// <summary>The events added since the last save, oldest first.</summary>
    IReadOnlyList<DomainEvent> PendingDomainEvents { get; }

    /// <summary>Forgets the events once persistence has recorded them (or dropped them while messaging is off).</summary>
    void ClearPendingDomainEvents();
}
