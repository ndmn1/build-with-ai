using Acme.Ticketing.Domain.Events;
using Riok.Mapperly.Abstractions;

namespace Acme.Ticketing.Application.Events;

/// <summary>
/// Entity → response mapping (A03, API-08). Commands become entities through the domain's
/// <see cref="Event.Create"/> and <c>Update</c> instead, which enforce the invariants.
/// </summary>
[Mapper]
public static partial class EventMapper
{
    [MapperIgnoreSource(nameof(Event.TenantId))]
    [MapperIgnoreSource(nameof(Event.IsDeleted))]
    [MapperIgnoreSource(nameof(Event.DeletedAt))]
    [MapperIgnoreSource(nameof(Event.DeletedBy))]
    public static partial EventResponse ToResponse(this Event source);
}
