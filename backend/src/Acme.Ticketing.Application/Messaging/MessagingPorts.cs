namespace Acme.Ticketing.Application.Messaging;

/// <summary>Sends an envelope to the transport. Returns when the broker has confirmed; throws <see cref="MessagePublishException"/> otherwise.</summary>
public interface IMessagePublisher
{
    Task PublishAsync(MessageEnvelope envelope, string? targetConsumer, CancellationToken cancellationToken);
}

/// <summary>
/// Delivers envelopes of the given types to a consumer's handler until the host stops. An unreadable body is passed on as an
/// envelope with <see cref="MessageEnvelope.UnsupportedReason"/> set, so the handler can answer <see cref="ConsumerResult.Dead(string)"/>.
/// </summary>
public interface IMessageSubscriber
{
    void Start(string consumer, IReadOnlyList<string> types, Func<MessageEnvelope, int, CancellationToken, Task<ConsumerResult>> handler);
}

/// <summary>One consumer of domain events. Throws to fail; the runner decides retry or dead.</summary>
public interface IDomainEventConsumer
{
    string Name { get; }

    IReadOnlyList<string> Types { get; }

    Task HandleAsync(MessageEnvelope envelope, CancellationToken cancellationToken);
}

/// <summary>A consumer that is always registered but takes part only while its capability is on; the host subscribes it only then.</summary>
public interface IToggledConsumer
{
    bool IsEnabled { get; }
}

/// <summary>An outbox row claimed by the relay.</summary>
public sealed record OutboxRecord(MessageEnvelope Envelope, int Attempts);

/// <summary>Unpublished rows and the age of the oldest, for the health check and the gauges.</summary>
public sealed record OutboxStats(int Pending, TimeSpan? OldestAge);

/// <summary>The outbox as the relay, the consumer runner and the health check see it. Reads across organizers.</summary>
public interface IOutboxStore
{
    Task<IReadOnlyList<OutboxRecord>> ClaimAsync(int batchSize, DateTimeOffset now, string claimedBy, int claimSeconds, CancellationToken cancellationToken);

    Task MarkPublishedAsync(Guid messageId, DateTimeOffset publishedAt, CancellationToken cancellationToken);

    Task ReleaseAsync(Guid messageId, string reason, CancellationToken cancellationToken);

    Task<OutboxStats> PendingStatsAsync(CancellationToken cancellationToken);

    /// <summary>True when a row with this message ID exists for this organizer (the runner's tenant check, research R117).</summary>
    Task<bool> ExistsForTenantAsync(Guid messageId, Guid tenantId, CancellationToken cancellationToken);
}

/// <summary>An event a consumer could not handle, set aside for an operator.</summary>
public sealed record DeadEvent(
    Guid Id,
    Guid TenantId,
    string Consumer,
    Guid MessageId,
    string Type,
    string Reason,
    int Attempts,
    DateTimeOffset DeadAt,
    DateTimeOffset? ReplayRequestedAt,
    DateTimeOffset? ReplayedAt);

/// <summary>Filters of the operator listing; every member optional. <see cref="Limit"/> defaults to 50, at most 1 000.</summary>
public sealed record DeadEventFilter(Guid? TenantId = null, string? Consumer = null, string? Type = null, int Limit = 50);

public interface IDeadEventStore
{
    Task AddAsync(DeadEvent deadEvent, CancellationToken cancellationToken);

    Task<IReadOnlyList<DeadEvent>> ListAsync(DeadEventFilter filter, CancellationToken cancellationToken);

    Task<DeadEvent?> GetAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>False when the row is unknown or already replayed.</summary>
    Task<bool> RequestReplayAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken);

    Task<IReadOnlyList<DeadEvent>> ClaimReplaysAsync(int batchSize, CancellationToken cancellationToken);

    Task MarkReplayedAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>False when the row is unknown or has a pending replay.</summary>
    Task<bool> RemoveAsync(Guid id, CancellationToken cancellationToken);
}

/// <summary>The idempotency record of the consumer runner. Used inside the caller's transaction.</summary>
public interface IConsumedMessages
{
    /// <summary>False means this consumer already handled this message.</summary>
    Task<bool> TryRecordAsync(string consumer, Guid messageId, Guid tenantId, CancellationToken cancellationToken);
}

/// <summary>
/// The transaction of one delivery (research R117): the consumed record and the consumer's effect use the same scoped unit of work
/// and commit together. Disposing without <see cref="CommitAsync"/> rolls back and discards pending changes.
/// </summary>
public interface IConsumerTransaction : IAsyncDisposable
{
    Task BeginAsync(CancellationToken cancellationToken);

    Task CommitAsync(CancellationToken cancellationToken);
}
