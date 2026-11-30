using System.Diagnostics.CodeAnalysis;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Events;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Events;
using Microsoft.EntityFrameworkCore;

namespace Acme.Ticketing.Infrastructure.Persistence.Repositories;

public sealed class EventRepository(TicketingDbContext dbContext) : Repository<Event>(dbContext), IEventRepository
{
    /// <summary>
    /// Title is a trimmed, case-insensitive contains; the start range is inclusive; the sort field is
    /// allow-listed and always tie-broken by ID. Count and page are two queries (research R17).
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
            .ToListAsync(cancellationToken);

        return (items, total);
    }
}
