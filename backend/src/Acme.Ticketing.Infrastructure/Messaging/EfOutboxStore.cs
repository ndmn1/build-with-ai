using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Acme.Ticketing.Infrastructure.Messaging;

/// <summary>
/// The outbox for the relay, the consumer runner and the health check (research R114). The relay and the health check read across organizers
/// by ignoring only the <c>Tenant</c> filter (the same exception the job work source has); <see cref="ExistsForTenantAsync"/> deliberately
/// does not, so the runner's tenant check runs through the filter of the handler's tenant scope (research R117). A claim is one statement
/// with <c>FOR UPDATE SKIP LOCKED</c>, so two copies never claim the same row; a claim lapses at <c>claimed_until</c>.
/// </summary>
public sealed class EfOutboxStore(TicketingDbContext dbContext, TimeProvider clock) : IOutboxStore, IOutboxRelayStore
{
    public async Task<IReadOnlyList<OutboxRecord>> ClaimAsync(int batchSize, DateTimeOffset now, string claimedBy, int claimSeconds, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(claimedBy);

        // Microsecond precision, so the rows read back below are found by the very values written here.
        var at = Entity.UtcMicroseconds(now);
        var until = Entity.UtcMicroseconds(now.AddSeconds(claimSeconds));
        var limit = Math.Max(1, batchSize);
        var claimed = await dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"""
            UPDATE outbox_messages
            SET claimed_by = {claimedBy}, claimed_until = {until}
            WHERE id IN (
                SELECT id FROM outbox_messages
                WHERE published_at IS NULL AND (claimed_until IS NULL OR claimed_until < {at})
                ORDER BY id
                LIMIT {limit}
                FOR UPDATE SKIP LOCKED)
            """,
            cancellationToken);
        if (claimed == 0)
        {
            return [];
        }

        var rows = await Rows()
            .Where(m => m.PublishedAt == null && m.ClaimedBy == claimedBy && m.ClaimedUntil == until)
            .OrderBy(m => m.Id)
            .ToListAsync(cancellationToken);
        return [.. rows.Select(ToRecord)];
    }

    public async Task MarkPublishedAsync(Guid messageId, DateTimeOffset publishedAt, CancellationToken cancellationToken) =>
        await dbContext.OutboxMessages
            .IgnoreQueryFilters([TicketingDbContext.TenantFilter])
            .Where(m => m.Id == messageId)
            .ExecuteUpdateAsync(
                s => s.SetProperty(m => m.PublishedAt, Entity.UtcMicroseconds(publishedAt))
                    .SetProperty(m => m.ClaimedBy, (string?)null)
                    .SetProperty(m => m.ClaimedUntil, (DateTimeOffset?)null),
                cancellationToken);

    public async Task ReleaseAsync(Guid messageId, string reason, CancellationToken cancellationToken)
    {
        var text = ReasonMask.Sanitize(reason);
        await dbContext.OutboxMessages
            .IgnoreQueryFilters([TicketingDbContext.TenantFilter])
            .Where(m => m.Id == messageId)
            .ExecuteUpdateAsync(
                s => s.SetProperty(m => m.Attempts, m => m.Attempts + 1)
                    .SetProperty(m => m.LastError, text)
                    .SetProperty(m => m.ClaimedBy, (string?)null)
                    .SetProperty(m => m.ClaimedUntil, (DateTimeOffset?)null),
                cancellationToken);
    }

    public async Task UnclaimAsync(IReadOnlyCollection<Guid> messageIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(messageIds);
        if (messageIds.Count == 0)
        {
            return;
        }

        var ids = messageIds.ToArray();
        await dbContext.OutboxMessages
            .IgnoreQueryFilters([TicketingDbContext.TenantFilter])
            .Where(m => ids.Contains(m.Id) && m.PublishedAt == null)
            .ExecuteUpdateAsync(
                s => s.SetProperty(m => m.ClaimedBy, (string?)null).SetProperty(m => m.ClaimedUntil, (DateTimeOffset?)null),
                cancellationToken);
    }

    public async Task<OutboxStats> PendingStatsAsync(CancellationToken cancellationToken)
    {
        var unpublished = Rows().Where(m => m.PublishedAt == null);
        var pending = await unpublished.CountAsync(cancellationToken);
        if (pending == 0)
        {
            return new OutboxStats(0, null);
        }

        var oldest = await unpublished.MinAsync(m => (DateTimeOffset?)m.OccurredAt, cancellationToken);
        var age = oldest is { } at ? clock.GetUtcNow() - at : (TimeSpan?)null;
        return new OutboxStats(pending, age is { } span && span < TimeSpan.Zero ? TimeSpan.Zero : age);
    }

    public Task<bool> ExistsForTenantAsync(Guid messageId, Guid tenantId, CancellationToken cancellationToken) =>
        dbContext.OutboxMessages.AsNoTracking().AnyAsync(m => m.Id == messageId && m.TenantId == tenantId, cancellationToken);

    public async Task<OutboxRecord?> GetAsync(Guid messageId, CancellationToken cancellationToken)
    {
        var row = await Rows().FirstOrDefaultAsync(m => m.Id == messageId, cancellationToken);
        return row is null ? null : ToRecord(row);
    }

    private IQueryable<OutboxMessage> Rows() =>
        dbContext.OutboxMessages.IgnoreQueryFilters([TicketingDbContext.TenantFilter]).AsNoTracking();

    private static OutboxRecord ToRecord(OutboxMessage row)
    {
        var data = EnvelopeSerializer.ReadData(row.Type, row.Version, row.Payload);
        var envelope = new MessageEnvelope(row.Id, row.CorrelationId, row.Type, row.Version, row.OccurredAt, row.TenantId, data);
        if (data is UnsupportedData)
        {
            envelope = envelope with { UnsupportedReason = "unsupported type or version, or unreadable payload" };
        }

        return new OutboxRecord(envelope, row.Attempts);
    }
}
