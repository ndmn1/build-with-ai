namespace Acme.Ticketing.Application.Live;

/// <summary>The figures of one ticket type in an <c>availability</c> update.</summary>
public sealed record TicketTypeFigure(Guid TicketTypeId, int Sold, int Held, int Available);

/// <summary>Payload of <c>availability</c>.</summary>
public sealed record AvailabilityPayload(Guid EventId, DateTimeOffset AsOf, IReadOnlyList<TicketTypeFigure> TicketTypes);

/// <summary>Payload of <c>orders</c>; <see cref="Change"/> is placed, paid, cancelled, refunded or expired.</summary>
public sealed record OrdersPayload(Guid EventId, DateTimeOffset AsOf, Guid OrderId, string Change, int TicketCount);

/// <summary>Payload of <c>check-ins</c>: the event's attendance count.</summary>
public sealed record CheckInsPayload(Guid EventId, DateTimeOffset AsOf, int Admitted);

/// <summary>Payload of <c>event-changes</c>.</summary>
public sealed record EventChangesPayload(Guid EventId, DateTimeOffset AsOf, IReadOnlyList<string> Kinds);

/// <summary>
/// One update for the subscribers of one organizer. The payload holds identifiers and counts only (FR-1225). The coalescing key is
/// <c>(tenant, kind, event, ticket type)</c>.
/// </summary>
public sealed record LiveUpdate(Guid TenantId, string Kind, Guid EventId, Guid? TicketTypeId, object Payload);

/// <summary>What became of a send.</summary>
public enum LiveSendResult
{
    Sent,
    Timeout,
    Backplane,
}

/// <summary>
/// Hands updates to the subscribers' hub. It addresses groups only and never waits beyond the send timeout; a failure is a result, not an
/// exception, because an update must never fail the change that caused it (FR-1229). Implemented in Api, where the hub lives.
/// </summary>
public interface ILiveSender
{
    Task<LiveSendResult> SendAsync(LiveUpdate update, CancellationToken cancellationToken);

    /// <summary>Tells every connection of the organizer that updates may have been missed.</summary>
    Task<LiveSendResult> SendResyncAsync(Guid tenantId, DateTimeOffset asOf, CancellationToken cancellationToken);
}

/// <summary>Live figures for the update payloads (research R137: through the repositories, never the cache decorators).</summary>
public interface ILiveFigures
{
    /// <summary>Sold, held and available of the event's ticket types (all of them when <paramref name="ticketTypeIds"/> is null); a deleted one is left out.</summary>
    Task<IReadOnlyList<TicketTypeFigure>> GetAvailabilityAsync(Guid eventId, IReadOnlyCollection<Guid>? ticketTypeIds, CancellationToken cancellationToken);

    /// <summary>The number of tickets of the event that were admitted.</summary>
    Task<int> GetAdmittedAsync(Guid eventId, CancellationToken cancellationToken);
}

/// <summary>Whether the backplane can be reached; true when there is none. Implemented in Infrastructure beside the health check.</summary>
public interface ILiveBackplaneProbe
{
    ValueTask<bool> IsReachableAsync(CancellationToken cancellationToken);
}

/// <summary>What sending knows about the backplane: set on a failed send, cleared on a successful one. Read by the readiness check.</summary>
public sealed class LiveState
{
    private volatile bool _backplaneFailing;

    public bool BackplaneFailing
    {
        get => _backplaneFailing;
        set => _backplaneFailing = value;
    }
}
