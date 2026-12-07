using Acme.Ticketing.Application.Jobs;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Acme.Ticketing.Infrastructure.Messaging;

/// <summary>
/// <see cref="IMessagingPurger"/> (research R120): raw <c>DELETE</c> in chunks of 500 rows per table, each chunk its own short
/// statement, until the batch size is reached or none is left. Published outbox rows go only when no dead event points to them;
/// an unpublished row is never selected. Statements use <c>FOR UPDATE SKIP LOCKED</c> and ignore tenants on purpose (raw SQL,
/// like the idempotency purge). Times come from the job's clock.
/// </summary>
public sealed class EfMessagingPurger(TicketingDbContext dbContext) : IMessagingPurger
{
    public const int ChunkSize = 500;

    public async Task<MessagingPurgeCounts> PurgeAsync(MessagingRetention retention, int batchSize, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(retention);
        var at = Entity.UtcMicroseconds(now);
        var outboxBefore = at - retention.Outbox;
        var consumedBefore = at - retention.Consumed;
        var deadBefore = at - retention.Dead;
        var recordsBefore = at - retention.NotificationRecords;
        var dayBefore = DateOnly.FromDateTime((at - retention.DailyCounts).UtcDateTime);

        var outbox = await ChunkedAsync(
            batchSize,
            chunk => dbContext.Database.ExecuteSqlAsync(
                $"""
                DELETE FROM outbox_messages
                WHERE id IN (
                    SELECT o.id FROM outbox_messages o
                    WHERE o.published_at IS NOT NULL AND o.published_at <= {outboxBefore}
                      AND NOT EXISTS (SELECT 1 FROM dead_events d WHERE d.message_id = o.id)
                    ORDER BY o.published_at, o.id
                    LIMIT {chunk}
                    FOR UPDATE SKIP LOCKED)
                """,
                cancellationToken),
            cancellationToken);
        var consumed = await ChunkedAsync(
            batchSize,
            chunk => dbContext.Database.ExecuteSqlAsync(
                $"""
                DELETE FROM consumed_messages
                WHERE (consumer, message_id) IN (
                    SELECT consumer, message_id FROM consumed_messages
                    WHERE processed_at <= {consumedBefore}
                    ORDER BY processed_at
                    LIMIT {chunk}
                    FOR UPDATE SKIP LOCKED)
                """,
                cancellationToken),
            cancellationToken);
        var dead = await ChunkedAsync(
            batchSize,
            chunk => dbContext.Database.ExecuteSqlAsync(
                $"""
                DELETE FROM dead_events
                WHERE id IN (
                    SELECT id FROM dead_events
                    WHERE dead_at <= {deadBefore}
                    ORDER BY dead_at, id
                    LIMIT {chunk}
                    FOR UPDATE SKIP LOCKED)
                """,
                cancellationToken),
            cancellationToken);
        var notifications = await ChunkedAsync(
            batchSize,
            chunk => dbContext.Database.ExecuteSqlAsync(
                $"""
                DELETE FROM notification_messages
                WHERE id IN (
                    SELECT id FROM notification_messages
                    WHERE created_at <= {recordsBefore} AND status IN ('sent', 'failed', 'skipped')
                    ORDER BY created_at, id
                    LIMIT {chunk}
                    FOR UPDATE SKIP LOCKED)
                """,
                cancellationToken),
            cancellationToken);
        var counts = await ChunkedAsync(
            batchSize,
            chunk => dbContext.Database.ExecuteSqlAsync(
                $"""
                DELETE FROM notification_daily_counts
                WHERE (tenant_id, day) IN (
                    SELECT tenant_id, day FROM notification_daily_counts
                    WHERE day < {dayBefore}
                    ORDER BY day
                    LIMIT {chunk}
                    FOR UPDATE SKIP LOCKED)
                """,
                cancellationToken),
            cancellationToken);
        var marks = await ChunkedAsync(
            batchSize,
            chunk => dbContext.Database.ExecuteSqlAsync(
                $"""
                DELETE FROM sold_out_marks
                WHERE (tenant_id, ticket_type_id) IN (
                    SELECT m.tenant_id, m.ticket_type_id FROM sold_out_marks m
                    WHERE NOT EXISTS (SELECT 1 FROM ticket_types t WHERE t.id = m.ticket_type_id)
                    LIMIT {chunk}
                    FOR UPDATE SKIP LOCKED)
                """,
                cancellationToken),
            cancellationToken);
        return new MessagingPurgeCounts(outbox, consumed, dead, notifications, counts, marks);
    }

    private static async Task<int> ChunkedAsync(int batchSize, Func<int, Task<int>> deleteChunk, CancellationToken cancellationToken)
    {
        var total = 0;
        while (total < batchSize && !cancellationToken.IsCancellationRequested)
        {
            var chunk = Math.Min(ChunkSize, batchSize - total);
            var deleted = await deleteChunk(chunk);
            total += deleted;
            if (deleted < chunk)
            {
                break;
            }
        }

        return total;
    }
}
