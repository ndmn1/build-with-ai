using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Application.Notifications;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Acme.Ticketing.Infrastructure.Notifications;

/// <summary>
/// The store of planned messages, daily counts and sold-out marks (research R121 to R123, R127). Planning, reading, the daily count
/// and the marks run in the current organizer's tenant scope (the named <c>Tenant</c> filter and the scope's tenant ID apply).
/// <see cref="ClaimDueAsync"/> and <see cref="QueueDepthAsync"/> read across organizers by ignoring only that filter, as the outbox
/// does; <see cref="UpdateAsync"/> and <see cref="ReleaseAsync"/> work by row ID. A claim is one statement with
/// <c>FOR UPDATE SKIP LOCKED</c>, so two copies never claim the same row; it lapses at <c>claimed_until</c>. The address of a
/// recipient is never written here, except a test message's own, which is cleared when the message is sent or failed.
/// </summary>
public sealed class EfNotificationStore(TicketingDbContext dbContext, ITenantContext tenantContext, TimeProvider clock) : INotificationStore
{
    public async Task<int> PlanAsync(IReadOnlyList<NotificationMessage> messages, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var inserted = 0;
        foreach (var m in messages)
        {
            // The unique index (tenant, coalesce(event_message_id, id), dedupe_key) turns a repeat into "nothing inserted".
            var at = Entity.UtcMicroseconds(clock.GetUtcNow());
            inserted += await dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO notification_messages
                    (id, tenant_id, event_message_id, kind, channel, recipient_kind, recipient_ref, recipient_masked, dedupe_key, to_address,
                     status, attempts, next_attempt_at, reason, created_at, updated_at, sent_at, expires_at)
                VALUES
                    ({m.Id}, {m.TenantId}, {m.EventMessageId}, {m.Kind}, {m.Channel}, {m.RecipientKind}, {m.RecipientRef}, {m.RecipientMasked}, {m.DedupeKey}, {m.ToAddress},
                     {m.Status}, {m.Attempts}, {Entity.UtcMicroseconds(m.NextAttemptAt)}, {m.Reason}, {Entity.UtcMicroseconds(m.CreatedAt)}, {at}, {m.SentAt}, {Entity.UtcMicroseconds(m.ExpiresAt)})
                ON CONFLICT DO NOTHING
                """,
                cancellationToken);
        }

        return inserted;
    }

    public async Task<IReadOnlyList<NotificationMessage>> ClaimDueAsync(
        int batchSize, IReadOnlyCollection<string> channels, DateTimeOffset now, string claimedBy, int claimSeconds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(channels);
        ArgumentException.ThrowIfNullOrWhiteSpace(claimedBy);
        if (channels.Count == 0)
        {
            return [];
        }

        var at = Entity.UtcMicroseconds(now);
        var until = Entity.UtcMicroseconds(now.AddSeconds(claimSeconds));
        var limit = Math.Max(1, batchSize);
        var channelArray = channels.ToArray();
        // RETURNING gives exactly the rows this statement claimed, even when another pass used the same time and holder.
        var claimed = await dbContext.Database.SqlQuery<Guid>(
            $"""
            UPDATE notification_messages
            SET claimed_by = {claimedBy}, claimed_until = {until}
            WHERE id IN (
                SELECT id FROM notification_messages
                WHERE status IN ('queued', 'retrying') AND next_attempt_at <= {at} AND channel = ANY({channelArray})
                  AND (claimed_until IS NULL OR claimed_until < {at})
                ORDER BY next_attempt_at, id
                LIMIT {limit}
                FOR UPDATE SKIP LOCKED)
            RETURNING id AS "Value"
            """).ToListAsync(cancellationToken);
        if (claimed.Count == 0)
        {
            return [];
        }

        var rows = await Rows()
            .Where(m => claimed.Contains(m.Id))
            .OrderBy(m => m.NextAttemptAt)
            .ThenBy(m => m.Id)
            .ToListAsync(cancellationToken);
        return [.. rows.Select(ToMessage)];
    }

    public async Task UpdateAsync(Guid id, NotificationUpdate update, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);
        var now = Entity.UtcMicroseconds(clock.GetUtcNow());
        var next = Entity.UtcMicroseconds(update.NextAttemptAt);
        var sentAt = update.SentAt is { } sent ? Entity.UtcMicroseconds(sent) : (DateTimeOffset?)null;
        var reason = update.Reason is null ? null : ReasonMask.Sanitize(update.Reason);
        var clearAddress = update.Status is NotificationStatus.Sent or NotificationStatus.Failed;
        await Rows()
            .Where(m => m.Id == id)
            .ExecuteUpdateAsync(
                s => s.SetProperty(m => m.Status, update.Status)
                    .SetProperty(m => m.Attempts, update.Attempts)
                    .SetProperty(m => m.NextAttemptAt, next)
                    .SetProperty(m => m.Reason, reason)
                    .SetProperty(m => m.SentAt, m => sentAt ?? m.SentAt)
                    .SetProperty(m => m.UpdatedAt, now)
                    .SetProperty(m => m.ClaimedBy, (string?)null)
                    .SetProperty(m => m.ClaimedUntil, (DateTimeOffset?)null)
                    .SetProperty(m => m.ToAddress, m => clearAddress ? null : m.ToAddress),
                cancellationToken);
    }

    public async Task ReleaseAsync(Guid id, DateTimeOffset nextAttemptAt, CancellationToken cancellationToken)
    {
        var now = Entity.UtcMicroseconds(clock.GetUtcNow());
        var next = Entity.UtcMicroseconds(nextAttemptAt);
        await Rows()
            .Where(m => m.Id == id)
            .ExecuteUpdateAsync(
                s => s.SetProperty(m => m.NextAttemptAt, next)
                    .SetProperty(m => m.UpdatedAt, now)
                    .SetProperty(m => m.ClaimedBy, (string?)null)
                    .SetProperty(m => m.ClaimedUntil, (DateTimeOffset?)null),
                cancellationToken);
    }

    public async Task<bool> RetryAsync(Guid id, DateTimeOffset now, DateTimeOffset newExpiry, CancellationToken cancellationToken)
    {
        var at = Entity.UtcMicroseconds(now);
        var expiry = Entity.UtcMicroseconds(newExpiry);
        var changed = await dbContext.NotificationMessages
            .Where(m => m.Id == id && m.Status == NotificationStatus.Failed)
            .ExecuteUpdateAsync(
                s => s.SetProperty(m => m.Status, NotificationStatus.Queued)
                    .SetProperty(m => m.Attempts, 0)
                    .SetProperty(m => m.NextAttemptAt, at)
                    .SetProperty(m => m.Reason, (string?)null)
                    .SetProperty(m => m.UpdatedAt, at)
                    .SetProperty(m => m.ExpiresAt, expiry)
                    .SetProperty(m => m.ClaimedBy, (string?)null)
                    .SetProperty(m => m.ClaimedUntil, (DateTimeOffset?)null),
                cancellationToken);
        return changed > 0;
    }

    public async Task<NotificationMessage?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var row = await dbContext.NotificationMessages.AsNoTracking().FirstOrDefaultAsync(m => m.Id == id, cancellationToken);
        return row is null ? null : ToMessage(row);
    }

    public async Task<(IReadOnlyList<NotificationMessage> Items, int TotalCount)> ListAsync(NotificationListQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var rows = dbContext.NotificationMessages.AsNoTracking().AsQueryable();
        if (query.Status is not null)
        {
            rows = rows.Where(m => m.Status == query.Status);
        }

        if (query.Channel is not null)
        {
            rows = rows.Where(m => m.Channel == query.Channel);
        }

        if (query.Kind is not null)
        {
            rows = rows.Where(m => m.Kind == query.Kind);
        }

        if (query.CreatedFrom is { } from)
        {
            var fromUtc = Entity.UtcMicroseconds(from);
            rows = rows.Where(m => m.CreatedAt >= fromUtc);
        }

        if (query.CreatedTo is { } to)
        {
            var toUtc = Entity.UtcMicroseconds(to);
            rows = rows.Where(m => m.CreatedAt < toUtc);
        }

        var total = await rows.CountAsync(cancellationToken);
        var ordered = (query.SortBy, query.Descending) switch
        {
            ("status", false) => rows.OrderBy(m => m.Status).ThenBy(m => m.Id),
            ("status", true) => rows.OrderByDescending(m => m.Status).ThenByDescending(m => m.Id),
            (_, false) => rows.OrderBy(m => m.CreatedAt).ThenBy(m => m.Id),
            _ => rows.OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id),
        };
        var pageSize = Math.Max(1, query.PageSize);
        var page = await ordered.Skip((Math.Max(1, query.Page) - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        return ([.. page.Select(ToMessage)], total);
    }

    public async Task<IReadOnlyDictionary<string, long>> QueueDepthAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var at = Entity.UtcMicroseconds(now);
        var counts = await Rows()
            .Where(m => (m.Status == NotificationStatus.Queued || m.Status == NotificationStatus.Retrying) && m.NextAttemptAt <= at)
            .GroupBy(m => m.Channel)
            .Select(g => new { Channel = g.Key, Count = g.LongCount() })
            .ToListAsync(cancellationToken);
        return counts.ToDictionary(c => c.Channel, c => c.Count, StringComparer.Ordinal);
    }

    public async Task<bool> TryIncrementDailyCountAsync(DateOnly day, int cap, CancellationToken cancellationToken)
    {
        // One conditional upsert: the insert wins the first call of a day, the update only runs below the cap.
        var tenantId = tenantContext.TenantId;
        var changed = await dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO notification_daily_counts (tenant_id, day, count) VALUES ({tenantId}, {day}, 1)
            ON CONFLICT (tenant_id, day) DO UPDATE SET count = notification_daily_counts.count + 1
            WHERE notification_daily_counts.count < {cap}
            """,
            cancellationToken);
        return changed > 0;
    }

    public async Task<bool> TryInsertSoldOutMarkAsync(Guid ticketTypeId, DateTimeOffset since, CancellationToken cancellationToken)
    {
        var tenantId = tenantContext.TenantId;
        var at = Entity.UtcMicroseconds(since);
        var inserted = await dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO sold_out_marks (tenant_id, ticket_type_id, since) VALUES ({tenantId}, {ticketTypeId}, {at}) ON CONFLICT DO NOTHING",
            cancellationToken);
        return inserted > 0;
    }

    public async Task DeleteSoldOutMarksAsync(IReadOnlyCollection<Guid> ticketTypeIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ticketTypeIds);
        if (ticketTypeIds.Count == 0)
        {
            return;
        }

        var ids = ticketTypeIds.ToArray();
        await dbContext.SoldOutMarks.Where(m => ids.Contains(m.TicketTypeId)).ExecuteDeleteAsync(cancellationToken);
    }

    private IQueryable<NotificationMessageRow> Rows() =>
        dbContext.NotificationMessages.IgnoreQueryFilters([TicketingDbContext.TenantFilter]).AsNoTracking();

    private static NotificationMessage ToMessage(NotificationMessageRow row) => new(
        row.Id, row.TenantId, row.EventMessageId, row.Kind, row.Channel, row.RecipientKind, row.RecipientRef, row.RecipientMasked, row.DedupeKey, row.ToAddress,
        row.Status, row.Attempts, row.NextAttemptAt, row.Reason, row.CreatedAt, row.SentAt, row.ExpiresAt);
}
