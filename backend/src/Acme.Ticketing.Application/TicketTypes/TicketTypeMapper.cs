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
    [MapperIgnoreSource(nameof(TicketType.TenantId))]
    public static partial TicketTypeResponse ToResponse(this TicketType source);
}
