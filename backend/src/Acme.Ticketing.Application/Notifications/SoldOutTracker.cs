using Acme.Ticketing.Application.Messaging;

namespace Acme.Ticketing.Application.Notifications;

/// <summary>
/// Derives "sold out" from live availability (research R122): the call that inserts the mark of a ticket type that is at zero is
/// the one that plans the alerts; a release (cancel, refund, expiry) or a capacity change that restores availability deletes the
/// mark, which starts a new sold-out state.
/// </summary>
public sealed class SoldOutTracker(INotificationStore store, ITicketAvailabilityReader availability, TimeProvider clock)
{
    /// <summary>The ticket types of a paid order that this call newly marked sold out (insert wins).</summary>
    public async Task<IReadOnlyList<TicketTypeAvailability>> NewlySoldOutAsync(OrderEventData order, CancellationToken cancellationToken)
    {
        var wanted = order.TicketTypes.Select(t => t.TicketTypeId).ToHashSet();
        if (wanted.Count == 0)
        {
            return [];
        }

        var current = await availability.GetForEventAsync(order.EventId, cancellationToken);
        var marked = new List<TicketTypeAvailability>();
        foreach (var ticketType in current.Where(t => wanted.Contains(t.TicketTypeId) && t.Available <= 0))
        {
            if (await store.TryInsertSoldOutMarkAsync(ticketType.TicketTypeId, clock.GetUtcNow(), cancellationToken))
            {
                marked.Add(ticketType);
            }
        }

        return marked;
    }

    /// <summary>An order released its tickets: their marks go.</summary>
    public Task ResetAsync(OrderEventData order, CancellationToken cancellationToken) =>
        order.TicketTypes.Count == 0
            ? Task.CompletedTask
            : store.DeleteSoldOutMarksAsync([.. order.TicketTypes.Select(t => t.TicketTypeId)], cancellationToken);

    /// <summary>A capacity change: the marks of the event's ticket types that now have availability go.</summary>
    public async Task ResetRestoredAsync(Guid eventId, CancellationToken cancellationToken)
    {
        var restored = (await availability.GetForEventAsync(eventId, cancellationToken)).Where(t => t.Available > 0).Select(t => t.TicketTypeId).ToList();
        if (restored.Count > 0)
        {
            await store.DeleteSoldOutMarksAsync(restored, cancellationToken);
        }
    }
}
