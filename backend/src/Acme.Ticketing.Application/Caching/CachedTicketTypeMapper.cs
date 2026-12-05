using Acme.Ticketing.Application.TicketTypes;
using Acme.Ticketing.Domain.Orders;
using Riok.Mapperly.Abstractions;

namespace Acme.Ticketing.Application.Caching;

/// <summary>Response ↔ cached shape (A03): the three live figures are dropped on the way in and added from fresh counts on the way out.</summary>
[Mapper]
public static partial class CachedTicketTypeMapper
{
    [MapperIgnoreSource(nameof(TicketTypeResponse.TicketsSold))]
    [MapperIgnoreSource(nameof(TicketTypeResponse.TicketsHeld))]
    [MapperIgnoreSource(nameof(TicketTypeResponse.TicketsAvailable))]
    public static partial CachedTicketType ToCached(this TicketTypeResponse source);

    public static TicketTypeResponse ToResponse(this CachedTicketType source, TicketCounts counts)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(counts);
        return source.ToResponseWithoutCounts() with
        {
            TicketsSold = counts.SoldOf(source.Id),
            TicketsHeld = counts.HeldOf(source.Id),
            TicketsAvailable = counts.AvailableOf(source.Id, source.Quantity),
        };
    }

    [MapperIgnoreTarget(nameof(TicketTypeResponse.TicketsSold))]
    [MapperIgnoreTarget(nameof(TicketTypeResponse.TicketsHeld))]
    [MapperIgnoreTarget(nameof(TicketTypeResponse.TicketsAvailable))]
    private static partial TicketTypeResponse ToResponseWithoutCounts(this CachedTicketType source);
}
