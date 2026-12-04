using System.Diagnostics.CodeAnalysis;
using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Events;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Events;
using Microsoft.EntityFrameworkCore;

namespace Acme.Ticketing.Infrastructure.Persistence.Repositories;

public sealed class EventRepository(TicketingDbContext dbContext, ITenantContext tenantContext)
    : Repository<Event>(dbContext), IEventRepository
{
    /// <summary>The event with its venue (for the response), tracked, through the tenant and soft-delete filters.</summary>
    public override Task<Event?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        Set.Include(e => e.Venue).FirstOrDefaultAsync(e => e.Id == id, cancellationToken);

    /// <summary>
    /// Marks only the event's own entry as modified. <see cref="DbSet{TEntity}.Update(TEntity)"/> would walk the graph
    /// and mark the loaded venue and ticket types modified too, bumping their versions and writing false
    /// <c>venue.updated</c> / <c>ticket-type.updated</c> audit records (research R39).
    /// </summary>
    public override void Update(Event entity) => DbContext.Entry(entity).State = EntityState.Modified;

    /// <summary>
    /// Title is a trimmed, case-insensitive contains; the start range is inclusive; the venue is exact; the sort field
    /// is allow-listed and always tie-broken by ID. Count and page are two queries (research R17).
    /// </summary>
    [SuppressMessage("Globalization", "CA1304:Specify CultureInfo", Justification = "Translated to SQL lower(); no .NET culture is involved.")]
    [SuppressMessage("Globalization", "CA1311:Specify a culture or use an invariant version", Justification = "Translated to SQL lower(); no .NET culture is involved.")]
    [SuppressMessage("Performance", "CA1862:Use the 'StringComparison' method overloads", Justification = "String comparison overloads do not translate to SQL; lower() + contains does, on every provider.")]
    public async Task<(IReadOnlyList<Event> Items, int TotalCount)> SearchAsync(ListEventsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var events = Set.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(query.Title))
        {
            var title = query.Title.Trim().ToLowerInvariant();
            events = events.Where(e => e.Title.ToLower().Contains(title));
        }

        if (query.StartsFrom is { } from)
        {
            var fromUtc = Entity.UtcMicroseconds(from);
            events = events.Where(e => e.StartsAt >= fromUtc);
        }

        if (query.StartsTo is { } to)
        {
            var toUtc = Entity.UtcMicroseconds(to);
            events = events.Where(e => e.StartsAt <= toUtc);
        }

        if (query.VenueId is { } venueId)
        {
            events = events.Where(e => e.VenueId == venueId);
        }

        var total = await events.CountAsync(cancellationToken);

        // A page that starts after the last match is empty: skip the query, and never compute an offset
        // that overflows an int (page=2147483647 would otherwise become a negative OFFSET and a 500).
        if (new PageRequest(query.Page, query.PageSize).SkipWithin(total) is not { } skip)
        {
            return ([], total);
        }

        var ordered = (query.SortField, query.SortDescending) switch
        {
            (EventSortField.Title, false) => events.OrderBy(e => e.Title),
            (EventSortField.Title, true) => events.OrderByDescending(e => e.Title),
            (EventSortField.CreatedAt, false) => events.OrderBy(e => e.CreatedAt),
            (EventSortField.CreatedAt, true) => events.OrderByDescending(e => e.CreatedAt),
            (EventSortField.StartsAt, true) => events.OrderByDescending(e => e.StartsAt),
            _ => events.OrderBy(e => e.StartsAt),
        };

        var items = await ordered
            .ThenBy(e => e.Id)
            .Skip(skip)
            .Take(query.PageSize)
            .Include(e => e.Venue)
            .ToListAsync(cancellationToken);

        return (items, total);
    }

    /// <summary>
    /// <c>SELECT … FOR UPDATE</c> / <c>FOR SHARE</c> cannot be expressed in LINQ, so this raw SQL names the tenant and the
    /// soft-delete rule itself instead of relying on the named query filters (plan.md Complexity Tracking). It returns only
    /// whether the row exists and its venue ID; a foreign, deleted or unknown event matches no row and takes no lock.
    /// </summary>
    public async Task<EventLock?> LockAsync(Guid eventId, bool forShare, CancellationToken cancellationToken)
    {
        RowLocks.EnsureInTransaction(DbContext);
        var tenantId = tenantContext.TenantId;

        var query = forShare
            ? DbContext.Database.SqlQuery<Guid?>(
                $"""
                SELECT venue_id AS "Value"
                FROM events
                WHERE id = {eventId} AND tenant_id = {tenantId} AND is_deleted = false
                FOR SHARE
                """)
            : DbContext.Database.SqlQuery<Guid?>(
                $"""
                SELECT venue_id AS "Value"
                FROM events
                WHERE id = {eventId} AND tenant_id = {tenantId} AND is_deleted = false
                FOR UPDATE
                """);
        var rows = await query.ToListAsync(cancellationToken);

        return rows.Count == 0 ? null : new EventLock(rows[0]);
    }

    /// <summary>The event with its venue and ticket types, tracked, through the normal filters.</summary>
    public Task<Event?> GetForChangeAsync(Guid id, CancellationToken cancellationToken) =>
        Set.Include(e => e.Venue)
            .Include(e => e.TicketTypes)
            .FirstOrDefaultAsync(e => e.Id == id, cancellationToken);

    /// <summary>Current events only: the soft-delete filter hides deleted ones (research R45).</summary>
    public Task<int> CountAtVenueAsync(Guid venueId, CancellationToken cancellationToken) =>
        Set.CountAsync(e => e.VenueId == venueId, cancellationToken);

    public Task<int> CountOverCapacityAsync(Guid venueId, int capacity, CancellationToken cancellationToken) =>
        Set.Where(e => e.VenueId == venueId)
            .CountAsync(e => e.TicketTypes.Sum(t => (long)t.Quantity) > capacity, cancellationToken);
}
