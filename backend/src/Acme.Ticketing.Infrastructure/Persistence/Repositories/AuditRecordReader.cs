using Acme.Ticketing.Application.Audit;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Domain.Audit;
using Acme.Ticketing.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace Acme.Ticketing.Infrastructure.Persistence.Repositories;

/// <summary>
/// Untracked, tenant-filtered reads of <c>audit_records</c> (research R31). Filters are exact matches; the time
/// range is <c>occurredFrom</c> inclusive and <c>occurredTo</c> exclusive; the order is fixed. Count and page are
/// two queries, and a page that starts after the last match needs no item query, as for events.
/// </summary>
public sealed class AuditRecordReader(TicketingDbContext dbContext) : IAuditRecordReader
{
    public async Task<(IReadOnlyList<AuditRecord> Items, int TotalCount)> SearchAsync(ListAuditRecordsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var records = dbContext.AuditRecords.AsNoTracking();

        if (query.ItemType is { } itemType)
        {
            records = records.Where(r => r.ItemType == itemType);
        }

        if (query.ItemId is { } itemId)
        {
            records = records.Where(r => r.ItemId == itemId);
        }

        if (query.ActorId is { } actorId)
        {
            records = records.Where(r => r.ActorId == actorId);
        }

        if (query.Action is { } action)
        {
            records = records.Where(r => r.Action == action);
        }

        if (query.OccurredFrom is { } from)
        {
            var fromUtc = Entity.UtcMicroseconds(from);
            records = records.Where(r => r.OccurredAt >= fromUtc);
        }

        if (query.OccurredTo is { } to)
        {
            var toUtc = Entity.UtcMicroseconds(to);
            records = records.Where(r => r.OccurredAt < toUtc);
        }

        var total = await records.CountAsync(cancellationToken);
        if (new PageRequest(query.Page, query.PageSize).SkipWithin(total) is not { } skip)
        {
            return ([], total);
        }

        var items = await records
            .OrderByDescending(r => r.OccurredAt)
            .ThenByDescending(r => r.Id)
            .Skip(skip)
            .Take(query.PageSize)
            .ToListAsync(cancellationToken);

        return (items, total);
    }
}
