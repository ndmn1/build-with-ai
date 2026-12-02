using Acme.Ticketing.Domain.Events;
using Acme.Ticketing.Domain.Venues;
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
    [MapperIgnoreSource(nameof(Event.VenueId))]
    [MapperIgnoreSource(nameof(Event.TicketTypes))]
    [MapperIgnoreSource(nameof(Event.TicketsOffered))]
    public static partial EventResponse ToResponse(this Event source);

    /// <summary>Only the venue's ID and name are part of an event response (FR-209).</summary>
    private static EventVenueResponse? ToEventVenue(Venue? venue) =>
        venue is null ? null : new EventVenueResponse(venue.Id, venue.Name);
}
