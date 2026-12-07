namespace Acme.Ticketing.Application.Messaging;

/// <summary>
/// What only the relay needs from the outbox besides <see cref="IOutboxStore"/>: reading one stored row (for a replay) and giving claimed
/// rows back without counting a failed attempt. Kept apart so <see cref="IOutboxStore"/> stays the contract of contracts/events.md.
/// </summary>
public interface IOutboxRelayStore
{
    /// <summary>The stored row as an envelope, or <see langword="null"/> when it no longer exists.</summary>
    Task<OutboxRecord?> GetAsync(Guid messageId, CancellationToken cancellationToken);

    /// <summary>Releases claimed rows that were not attempted (a failure or a shutdown stopped the batch), without raising <c>attempts</c>.</summary>
    Task UnclaimAsync(IReadOnlyCollection<Guid> messageIds, CancellationToken cancellationToken);
}
