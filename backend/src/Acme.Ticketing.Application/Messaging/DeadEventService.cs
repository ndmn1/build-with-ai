namespace Acme.Ticketing.Application.Messaging;

/// <summary>Dead events for the operations tool: list, show, ask for a replay, remove (research R119, contracts/operations-cli.md).</summary>
public sealed class DeadEventService(IDeadEventStore store, TimeProvider clock)
{
    public const int MaxLimit = 1000;

    public Task<IReadOnlyList<DeadEvent>> ListAsync(DeadEventFilter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var limit = filter.Limit <= 0 ? 50 : Math.Min(filter.Limit, MaxLimit);
        return store.ListAsync(filter with { Limit = limit }, cancellationToken);
    }

    public Task<DeadEvent?> GetAsync(Guid id, CancellationToken cancellationToken) => store.GetAsync(id, cancellationToken);

    /// <summary>Marks the event for replay; the relay republishes it to its consumer alone. False when unknown or already replayed.</summary>
    public Task<bool> ReplayAsync(Guid id, CancellationToken cancellationToken) =>
        store.RequestReplayAsync(id, clock.GetUtcNow(), cancellationToken);

    /// <summary>Asks for a replay of every event the filter matches that is not replayed yet. Returns how many were marked.</summary>
    public async Task<int> ReplayAllAsync(DeadEventFilter filter, CancellationToken cancellationToken)
    {
        var rows = await ListAsync(filter, cancellationToken);
        var marked = 0;
        foreach (var row in rows.Where(r => r.ReplayedAt is null))
        {
            if (await store.RequestReplayAsync(row.Id, clock.GetUtcNow(), cancellationToken))
            {
                marked++;
            }
        }

        return marked;
    }

    /// <summary>False when unknown or a replay is pending.</summary>
    public Task<bool> RemoveAsync(Guid id, CancellationToken cancellationToken) => store.RemoveAsync(id, cancellationToken);
}
