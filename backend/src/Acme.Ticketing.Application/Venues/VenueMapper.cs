using Acme.Ticketing.Domain.Venues;
using Riok.Mapperly.Abstractions;

namespace Acme.Ticketing.Application.Venues;

/// <summary>
/// Entity → response mapping (A03, API-08). Commands become entities through <see cref="Venue.Create"/> and
/// <c>Update</c> instead, which enforce the field rules.
/// </summary>
[Mapper]
public static partial class VenueMapper
{
    [MapperIgnoreSource(nameof(Venue.TenantId))]
    public static partial VenueResponse ToResponse(this Venue source);
}
