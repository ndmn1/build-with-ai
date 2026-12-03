using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.TicketTypes;
using Acme.Ticketing.Domain.TicketTypes;
using Microsoft.EntityFrameworkCore;

namespace Acme.Ticketing.Infrastructure.Persistence.Repositories;

/// <summary>Tenant-filtered reads of <c>ticket_types</c> (research R47). Writes go through the event aggregate.</summary>
public sealed class TicketTypeRepository(TicketingDbContext dbContext) : ITicketTypeRepository
{
    public Task<TicketType?> GetAsync(Guid eventId, Guid id, CancellationToken cancellationToken) =>
        dbContext.TicketTypes.AsNoTracking().FirstOrDefaultAsync(t => t.EventId == eventId && t.Id == id, cancellationToken);

    /// <summary>
    /// The sort field is allow-listed and always tie-broken by ID. A missing sales start sorts as PostgreSQL does by
    /// default: last ascending, first descending. Count, sum and page are separate queries.
    /// </summary>
    public async Task<(IReadOnlyList<TicketType> Items, int TotalCount, long TicketsOffered)> SearchAsync(
        ListTicketTypesQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var ticketTypes = dbContext.TicketTypes.AsNoTracking().Where(t => t.EventId == query.EventId);

        var total = await ticketTypes.CountAsync(cancellationToken);
        if (total == 0)
        {
            return ([], 0, 0);
        }

        var offered = await ticketTypes.SumAsync(t => (long)t.Quantity, cancellationToken);
        if (new PageRequest(query.Page, query.PageSize).SkipWithin(total) is not { } skip)
        {
            return ([], total, offered);
        }

        var ordered = (query.SortField, query.SortDescending) switch
        {
            (TicketTypeSortField.Name, false) => ticketTypes.OrderBy(t => t.Name),
            (TicketTypeSortField.Name, true) => ticketTypes.OrderByDescending(t => t.Name),
            (TicketTypeSortField.SalesStartsAt, false) => ticketTypes.OrderBy(t => t.SalesStartsAt),
            (TicketTypeSortField.SalesStartsAt, true) => ticketTypes.OrderByDescending(t => t.SalesStartsAt),
            (TicketTypeSortField.CreatedAt, false) => ticketTypes.OrderBy(t => t.CreatedAt),
            (TicketTypeSortField.CreatedAt, true) => ticketTypes.OrderByDescending(t => t.CreatedAt),
            (TicketTypeSortField.Price, true) => ticketTypes.OrderByDescending(t => t.Price),
            _ => ticketTypes.OrderBy(t => t.Price),
        };

        var items = await ordered
            .ThenBy(t => t.Id)
            .Skip(skip)
            .Take(query.PageSize)
            .ToListAsync(cancellationToken);

        return (items, total, offered);
    }

    public void MarkUpdated(TicketType ticketType) => dbContext.Entry(ticketType).State = EntityState.Modified;
}
