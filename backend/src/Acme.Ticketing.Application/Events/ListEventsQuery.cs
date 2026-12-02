namespace Acme.Ticketing.Application.Events;

/// <summary>The allow-listed sort fields for the event list (API-09, FR-026).</summary>
public enum EventSortField
{
    StartsAt,
    Title,
    CreatedAt,
}

/// <summary>
/// Input for <see cref="IEventService.ListAsync"/>: one page, optional filters (title contains, inclusive
/// start range, venue) and one sort field. Every order is tie-broken by ID ascending.
/// </summary>
public sealed record ListEventsQuery(
    int Page,
    int PageSize,
    string? Title,
    DateTimeOffset? StartsFrom,
    DateTimeOffset? StartsTo,
    EventSortField SortField,
    bool SortDescending,
    Guid? VenueId = null);
