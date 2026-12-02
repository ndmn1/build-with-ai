using Acme.Ticketing.Api.Contracts.Events;
using Acme.Ticketing.Application.Events;
using Riok.Mapperly.Abstractions;

namespace Acme.Ticketing.Api.Mapping;

/// <summary>
/// Request DTO → command/query mapping (API-08). Runs after validation, so required values are present.
/// </summary>
[Mapper(ThrowOnMappingNullMismatch = true)]
public static partial class EventsApiMapper
{
    public static partial CreateEventCommand ToCommand(this CreateEventRequest request);

    public static partial UpdateEventCommand ToCommand(this UpdateEventRequest request, Guid id);

    /// <summary>Parses the <c>sort</c> value (<c>-</c> prefix = descending) into the allow-listed field.</summary>
    public static ListEventsQuery ToQuery(this ListEventsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var sort = string.IsNullOrEmpty(request.Sort) ? ListEventsRequest.DefaultSort : request.Sort;
        var descending = sort.StartsWith('-');
        var field = Enum.Parse<EventSortField>(descending ? sort[1..] : sort, ignoreCase: true);

        return new ListEventsQuery(
            request.Page,
            request.PageSize,
            string.IsNullOrWhiteSpace(request.Title) ? null : request.Title.Trim(),
            request.StartsFrom,
            request.StartsTo,
            field,
            descending,
            request.VenueId);
    }
}
