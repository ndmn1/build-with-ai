using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Acme.Ticketing.Infrastructure.Messaging;

/// <summary>
/// <c>dead_events</c> for the runner, the relay and the operations tool. Reads across organizers by ignoring only the <c>Tenant</c>
/// filter (the same exception as the job work source). Reasons are masked on the way in, whatever the caller passed.
/// </summary>
public sealed class EfDeadEventStore(TicketingDbContext dbContext) : IDeadEventStore
{
    public async Task AddAsync(DeadEvent deadEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(deadEvent);
        var reason = ReasonMask.Sanitize(deadEvent.Reason);

        // One dead event per consumer and message: a repeat (redelivery after a crash) is ignored.
        await dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO dead_events (id, tenant_id, consumer, message_id, type, reason, attempts, dead_at)
            VALUES ({deadEvent.Id}, {deadEvent.TenantId}, {deadEvent.Consumer}, {deadEvent.MessageId}, {deadEvent.Type}, {reason}, {deadEvent.Attempts}, {deadEvent.DeadAt})
            ON CONFLICT (consumer, message_id) DO NOTHING
            """,
            cancellationToken);
    }

    public async Task<IReadOnlyList<DeadEvent>> ListAsync(DeadEventFilter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var query = Rows();
        if (filter.TenantId is { } tenant)
        {
            query = query.Where(d => d.TenantId == tenant);
        }

        if (!string.IsNullOrEmpty(filter.Consumer))
        {
            query = query.Where(d => d.Consumer == filter.Consumer);
        }

        if (!string.IsNullOrEmpty(filter.Type))
        {
            query = query.Where(d => d.Type == filter.Type);
        }

        var limit = filter.Limit <= 0 ? 50 : Math.Min(filter.Limit, 1000);
        var rows = await query.OrderByDescending(d => d.DeadAt).ThenBy(d => d.Id).Take(limit).ToListAsync(cancellationToken);
        return [.. rows.Select(ToRecord)];
    }

    public async Task<DeadEvent?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var row = await Rows().FirstOrDefaultAsync(d => d.Id == id, cancellationToken);
        return row is null ? null : ToRecord(row);
    }

    public async Task<bool> RequestReplayAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken) =>
        await dbContext.DeadEvents
            .IgnoreQueryFilters([TicketingDbContext.TenantFilter])
            .Where(d => d.Id == id && d.ReplayedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.ReplayRequestedAt, d => d.ReplayRequestedAt ?? now), cancellationToken) == 1;

    public async Task<IReadOnlyList<DeadEvent>> ClaimReplaysAsync(int batchSize, CancellationToken cancellationToken)
    {
        var rows = await Rows()
            .Where(d => d.ReplayRequestedAt != null && d.ReplayedAt == null)
            .OrderBy(d => d.ReplayRequestedAt)
            .ThenBy(d => d.Id)
            .Take(Math.Max(1, batchSize))
            .ToListAsync(cancellationToken);
        return [.. rows.Select(ToRecord)];
    }

    public async Task MarkReplayedAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken) =>
        await dbContext.DeadEvents
            .IgnoreQueryFilters([TicketingDbContext.TenantFilter])
            .Where(d => d.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.ReplayedAt, now), cancellationToken);

    public async Task<bool> RemoveAsync(Guid id, CancellationToken cancellationToken) =>
        await dbContext.DeadEvents
            .IgnoreQueryFilters([TicketingDbContext.TenantFilter])
            .Where(d => d.Id == id && (d.ReplayRequestedAt == null || d.ReplayedAt != null))
            .ExecuteDeleteAsync(cancellationToken) == 1;

    private IQueryable<DeadEventRow> Rows() =>
        dbContext.DeadEvents.IgnoreQueryFilters([TicketingDbContext.TenantFilter]).AsNoTracking();

    private static DeadEvent ToRecord(DeadEventRow r) =>
        new(r.Id, r.TenantId, r.Consumer, r.MessageId, r.Type, r.Reason, r.Attempts, r.DeadAt, r.ReplayRequestedAt, r.ReplayedAt);
}
