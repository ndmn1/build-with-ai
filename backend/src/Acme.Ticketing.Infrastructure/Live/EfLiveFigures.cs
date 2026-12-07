using Acme.Ticketing.Application.CheckIns;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Live;
using Acme.Ticketing.Application.Orders;
using Acme.Ticketing.Application.TicketTypes;
using Acme.Ticketing.Domain.TicketTypes;

namespace Acme.Ticketing.Infrastructure.Live;

/// <summary>
/// The live figures of an update (research R137): the same repositories the API's ticket type and attendance endpoints use, read now in
/// the current organizer's scope, never through the cache decorators, so a cached figure can neither hide nor invent a change.
/// </summary>
public sealed class EfLiveFigures(ITicketTypeRepository ticketTypes, IOrderRepository orders, ICheckInRepository checkIns, TimeProvider clock) : ILiveFigures
{
    public async Task<IReadOnlyList<TicketTypeFigure>> GetAvailabilityAsync(
        Guid eventId, IReadOnlyCollection<Guid>? ticketTypeIds, CancellationToken cancellationToken)
    {
        var found = new List<TicketType>();
        if (ticketTypeIds is null)
        {
            for (var page = 1; ; page++)
            {
                var (items, total, _) = await ticketTypes.SearchAsync(
                    new ListTicketTypesQuery(eventId, page, PageRequest.MaxPageSize, TicketTypeSortField.CreatedAt, false), cancellationToken);
                found.AddRange(items);
                if (items.Count == 0 || found.Count >= total)
                {
                    break;
                }
            }
        }
        else
        {
            foreach (var id in ticketTypeIds)
            {
                if (await ticketTypes.GetAsync(eventId, id, cancellationToken) is { } ticketType)
                {
                    found.Add(ticketType);
                }
            }
        }

        if (found.Count == 0)
        {
            return [];
        }

        var counts = await orders.GetTicketCountsAsync([.. found.Select(t => t.Id)], clock.GetUtcNow(), cancellationToken);
        return [.. found.Select(t => new TicketTypeFigure(t.Id, counts.SoldOf(t.Id), counts.HeldOf(t.Id), counts.AvailableOf(t.Id, t.Quantity)))];
    }

    public async Task<int> GetAdmittedAsync(Guid eventId, CancellationToken cancellationToken) =>
        (await checkIns.GetAttendanceAsync(eventId, cancellationToken)).Sum(r => r.CheckedIn);
}
