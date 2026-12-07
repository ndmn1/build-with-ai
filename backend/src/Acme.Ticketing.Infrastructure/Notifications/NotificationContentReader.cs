using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Application.Notifications;
using Acme.Ticketing.Domain.Events;
using Acme.Ticketing.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Acme.Ticketing.Infrastructure.Notifications;

/// <summary>
/// The current business data a message is rendered from (research R123, R125): read live, in the current organizer's scope through the
/// tenant and soft-delete filters, rebuilt on every send and never stored. An order's tickets carry their code here; the dispatcher's
/// renderer shows it in the attendee's own confirmation only (FR-1221).
/// </summary>
public sealed class NotificationContentReader(TicketingDbContext dbContext) : INotificationContentReader
{
    private const string Utc = "UTC";

    public async Task<OrderContent?> GetOrderAsync(Guid orderId, CancellationToken cancellationToken)
    {
        var order = await dbContext.Orders.AsNoTracking()
            .Include(o => o.Lines)
            .Include(o => o.Tickets)
            .AsSplitQuery()
            .FirstOrDefaultAsync(o => o.Id == orderId, cancellationToken);
        if (order is null)
        {
            return null;
        }

        var content = await GetEventAsync(order.EventId, cancellationToken);
        if (content is null)
        {
            return null;
        }

        var names = order.Lines.ToDictionary(l => l.Id, l => l.TicketTypeName);
        var tickets = order.Tickets
            .OrderBy(t => t.Id)
            .Select(t => new TicketLine(names.GetValueOrDefault(t.OrderLineId, string.Empty), t.Code))
            .ToList();
        return new OrderContent(order.Id, order.Id.ToString()[..8], content, tickets);
    }

    public async Task<EventContent?> GetEventAsync(Guid eventId, CancellationToken cancellationToken)
    {
        var row = await dbContext.Set<Event>().AsNoTracking()
            .Where(e => e.Id == eventId)
            .Select(e => new { e.Id, e.Title, e.StartsAt, e.EndsAt, VenueName = e.Venue == null ? null : e.Venue.Name, TimeZone = e.Venue == null ? null : e.Venue.TimeZone, e.TenantId })
            .FirstOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            return null;
        }

        var organizer = await dbContext.Organizers.AsNoTracking()
            .Where(o => o.Id == row.TenantId)
            .Select(o => o.Name)
            .FirstOrDefaultAsync(cancellationToken);
        return new EventContent(row.Id, row.Title, row.StartsAt, row.EndsAt, row.VenueName, string.IsNullOrWhiteSpace(row.TimeZone) ? Utc : row.TimeZone, organizer ?? string.Empty);
    }

    public async Task<MessageEnvelope?> GetSourceEventAsync(Guid eventMessageId, CancellationToken cancellationToken)
    {
        var row = await dbContext.OutboxMessages.AsNoTracking().FirstOrDefaultAsync(m => m.Id == eventMessageId, cancellationToken);
        if (row is null)
        {
            return null;
        }

        var data = EnvelopeSerializer.ReadData(row.Type, row.Version, row.Payload);
        var envelope = new MessageEnvelope(row.Id, row.CorrelationId, row.Type, row.Version, row.OccurredAt, row.TenantId, data);
        return data is UnsupportedData ? envelope with { UnsupportedReason = "unsupported type or version, or unreadable payload" } : envelope;
    }

    public Task<string?> GetTicketTypeNameAsync(Guid ticketTypeId, CancellationToken cancellationToken) =>
        dbContext.TicketTypes.AsNoTracking().Where(t => t.Id == ticketTypeId).Select(t => (string?)t.Name).FirstOrDefaultAsync(cancellationToken);
}

/// <summary>
/// Live availability for the sold-out derivation (research R122): the same repositories the API's ticket type endpoints use, never the
/// cache decorators, so a stale cached figure cannot hide or invent a sold-out state.
/// </summary>
public sealed class TicketAvailabilityReader(
    Application.TicketTypes.ITicketTypeRepository ticketTypes,
    Application.Orders.IOrderRepository orders,
    TimeProvider clock) : ITicketAvailabilityReader
{
    public async Task<IReadOnlyList<TicketTypeAvailability>> GetForEventAsync(Guid eventId, CancellationToken cancellationToken)
    {
        var all = new List<Domain.TicketTypes.TicketType>();
        for (var page = 1; ; page++)
        {
            var (items, total, _) = await ticketTypes.SearchAsync(
                new Application.TicketTypes.ListTicketTypesQuery(eventId, page, Application.Common.PageRequest.MaxPageSize, Application.TicketTypes.TicketTypeSortField.CreatedAt, false),
                cancellationToken);
            all.AddRange(items);
            if (items.Count == 0 || all.Count >= total)
            {
                break;
            }
        }

        if (all.Count == 0)
        {
            return [];
        }

        var counts = await orders.GetTicketCountsAsync([.. all.Select(t => t.Id)], clock.GetUtcNow(), cancellationToken);
        return [.. all.Select(t => new TicketTypeAvailability(t.Id, t.Name, counts.AvailableOf(t.Id, t.Quantity)))];
    }
}
