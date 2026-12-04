using Acme.Ticketing.Domain.Orders;
using Acme.Ticketing.Domain.TicketTypes;
using Riok.Mapperly.Abstractions;

namespace Acme.Ticketing.Application.TicketTypes;

/// <summary>
/// Entity → response mapping (A03, API-08). Commands become entities through the event aggregate's ticket type
/// methods instead, which enforce the rules.
/// </summary>
[Mapper]
public static partial class TicketTypeMapper
{
    /// <summary>The ticket type with its sold, held and available tickets from <paramref name="counts"/>.</summary>
    public static TicketTypeResponse ToResponse(this TicketType source, TicketCounts counts)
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

    [MapperIgnoreSource(nameof(TicketType.TenantId))]
    [MapperIgnoreTarget(nameof(TicketTypeResponse.TicketsSold))]
    [MapperIgnoreTarget(nameof(TicketTypeResponse.TicketsHeld))]
    [MapperIgnoreTarget(nameof(TicketTypeResponse.TicketsAvailable))]
    private static partial TicketTypeResponse ToResponseWithoutCounts(this TicketType source);
}
