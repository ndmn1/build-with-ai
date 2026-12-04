using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.CheckIns;
using Acme.Ticketing.Domain.CheckIns;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Events;
using Acme.Ticketing.Domain.Orders;
using Acme.Ticketing.Domain.TicketTypes;
using Microsoft.EntityFrameworkCore;

namespace Acme.Ticketing.Infrastructure.Persistence.Repositories;

/// <summary>
/// EF Core access to check-ins (feature 006 research R83, R88, R89). Only <see cref="LockTicketAsync"/> is raw SQL, and it
/// names the tenant explicitly (plan.md Complexity Tracking). Everything else is LINQ through the named <c>Tenant</c> query
/// filter, so another organizer's ticket, event or check-in is simply not found. The event is read with the soft-delete
/// filter off, so a deleted event is "not open" and not "not found".
/// </summary>
public sealed class CheckInRepository(TicketingDbContext dbContext, ITenantContext tenantContext)
    : Repository<CheckIn>(dbContext), ICheckInRepository
{
    public Task<TicketForCheckIn?> FindTicketByCodeAsync(string code, CancellationToken cancellationToken) =>
        DbContext.Set<Ticket>()
            .AsNoTracking()
            .Where(t => t.Code == code)
            .Join(
                DbContext.Set<OrderLine>().AsNoTracking(),
                t => t.OrderLineId,
                l => l.Id,
                (t, l) => new TicketForCheckIn(t.Id, t.EventId, t.Status, l.TicketTypeId, l.TicketTypeName))
            .FirstOrDefaultAsync(cancellationToken);

    public Task<CheckInEvent?> FindEventAsync(Guid eventId, CancellationToken cancellationToken) =>
        DbContext.Set<Event>()
            .IgnoreQueryFilters([TicketingDbContext.SoftDeleteFilter])
            .AsNoTracking()
            .Where(e => e.Id == eventId)
            .Select(e => new CheckInEvent(e.Id, e.Title, e.StartsAt, e.EndsAt, e.IsDeleted))
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<bool> LockTicketAsync(Guid ticketId, CancellationToken cancellationToken)
    {
        RowLocks.EnsureInTransaction(DbContext);
        var tenantId = tenantContext.TenantId;
        var locked = await DbContext.Database
            .SqlQuery<int>(
                $"""
                SELECT 1 AS "Value" FROM tickets
                WHERE id = {ticketId} AND tenant_id = {tenantId}
                FOR UPDATE
                """)
            .ToListAsync(cancellationToken);
        return locked.Count > 0;
    }

    public async Task<TicketStatus?> GetTicketStatusAsync(Guid ticketId, CancellationToken cancellationToken)
    {
        var statuses = await DbContext.Set<Ticket>()
            .AsNoTracking()
            .Where(t => t.Id == ticketId)
            .Select(t => t.Status)
            .ToListAsync(cancellationToken);
        return statuses.Count == 0 ? null : statuses[0];
    }

    public Task<CheckIn?> FindForTicketAsync(Guid ticketId, CancellationToken cancellationToken) =>
        Set.AsNoTracking().FirstOrDefaultAsync(c => c.TicketId == ticketId, cancellationToken);

    public async Task<IReadOnlyList<CheckInListItemResponse>> SearchAsync(ListCheckInsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var rows = Set.AsNoTracking().Where(c => c.EventId == query.EventId);

        if (query.Gate is { } gate)
        {
            // Exact match ignoring case: ILIKE with the LIKE wildcards of the value escaped.
            var pattern = gate.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);
            rows = rows.Where(c => c.Gate != null && EF.Functions.ILike(c.Gate, pattern));
        }

        if (query.StaffId is { } staffId)
        {
            rows = rows.Where(c => c.StaffId == staffId);
        }

        if (query.From is { } from)
        {
            var fromUtc = Entity.UtcMicroseconds(from);
            rows = rows.Where(c => c.CheckedInAt >= fromUtc);
        }

        if (query.To is { } to)
        {
            var toUtc = Entity.UtcMicroseconds(to);
            rows = rows.Where(c => c.CheckedInAt <= toUtc);
        }

        // Keyset: strictly after the last row of the previous page in (checked_in_at DESC, id DESC) order.
        if (query.CursorAt is { } cursorAt && query.CursorId is { } cursorId)
        {
            var at = Entity.UtcMicroseconds(cursorAt);
            rows = rows.Where(c => c.CheckedInAt < at || (c.CheckedInAt == at && c.Id.CompareTo(cursorId) < 0));
        }

        return await (
                from c in rows
                join t in DbContext.Set<Ticket>().AsNoTracking() on c.TicketId equals t.Id
                orderby c.CheckedInAt descending, c.Id descending
                select new CheckInListItemResponse(
                    c.Id,
                    c.TicketId,
                    t.Code.Substring(0, TicketCodeFormat.MaskedPrefixLength),
                    c.TicketTypeName,
                    c.CheckedInAt,
                    c.Gate,
                    c.StaffId,
                    c.StaffName))
            .Take(query.PageSize + 1)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<AttendanceRow>> GetAttendanceAsync(Guid eventId, CancellationToken cancellationToken)
    {
        // One grouped statement over the event's tickets (one snapshot, so the three numbers agree): issued = valid or
        // checked in, checked in = has a check-in, not yet = valid without one.
        var groups = await (
            from t in DbContext.Set<Ticket>().AsNoTracking()
            where t.EventId == eventId
            join l in DbContext.Set<OrderLine>().AsNoTracking() on t.OrderLineId equals l.Id
            join c in Set.AsNoTracking() on t.Id equals c.TicketId into checkIns
            from c in checkIns.DefaultIfEmpty()
            group new { t.Status, CheckedIn = c != null } by new { l.TicketTypeId, l.TicketTypeName } into g
            select new
            {
                g.Key.TicketTypeId,
                g.Key.TicketTypeName,
                Issued = g.Count(x => x.Status == TicketStatus.Valid || x.CheckedIn),
                CheckedIn = g.Count(x => x.CheckedIn),
                NotYet = g.Count(x => x.Status == TicketStatus.Valid && !x.CheckedIn),
            }).ToListAsync(cancellationToken);

        var types = await DbContext.Set<TicketType>()
            .AsNoTracking()
            .Where(t => t.EventId == eventId)
            .Select(t => new { t.Id, t.Name })
            .ToListAsync(cancellationToken);
        var currentNames = types.ToDictionary(t => t.Id, t => t.Name);

        // A ticket type renamed after sales has groups under each old name: one group per type, under its current name.
        var rows = groups
            .GroupBy(g => g.TicketTypeId is { } id ? (object)id : g.TicketTypeName)
            .Select(g =>
            {
                var first = g.First();
                var name = first.TicketTypeId is { } id && currentNames.TryGetValue(id, out var current) ? current : first.TicketTypeName;
                return new AttendanceRow(first.TicketTypeId, name, g.Sum(x => x.Issued), g.Sum(x => x.CheckedIn), g.Sum(x => x.NotYet));
            })
            .ToList();

        var listed = rows.Where(r => r.TicketTypeId.HasValue).Select(r => r.TicketTypeId!.Value).ToHashSet();
        rows.AddRange(types.Where(t => !listed.Contains(t.Id)).Select(t => new AttendanceRow(t.Id, t.Name, 0, 0, 0)));
        return [.. rows.OrderBy(r => r.TicketTypeName, StringComparer.Ordinal).ThenBy(r => r.TicketTypeId)];
    }

    public async Task<TicketLookupRow?> LookupAsync(string code, CancellationToken cancellationToken)
    {
        var rows = await (
            from t in DbContext.Set<Ticket>().AsNoTracking()
            where t.Code == code
            join l in DbContext.Set<OrderLine>().AsNoTracking() on t.OrderLineId equals l.Id
            join e in DbContext.Set<Event>().IgnoreQueryFilters([TicketingDbContext.SoftDeleteFilter]).AsNoTracking() on t.EventId equals e.Id
            join c in Set.AsNoTracking() on t.Id equals c.TicketId into checkIns
            from c in checkIns.DefaultIfEmpty()
            select new TicketLookupRow(
                t.Id,
                t.EventId,
                e.Title,
                t.Status,
                l.TicketTypeName,
                c == null ? null : c.CheckedInAt,
                c == null ? null : c.Gate,
                c == null ? null : c.StaffName))
            .Take(1)
            .ToListAsync(cancellationToken);
        return rows.Count == 0 ? null : rows[0];
    }
}
