using Acme.Ticketing.Api.Contracts.TicketTypes;
using Acme.Ticketing.Application.TicketTypes;
using Riok.Mapperly.Abstractions;

namespace Acme.Ticketing.Api.Mapping;

/// <summary>
/// Request DTO → command/query mapping (API-08). Runs after validation, so required values are present.
/// </summary>
[Mapper(ThrowOnMappingNullMismatch = true)]
public static partial class TicketTypesApiMapper
{
    public static partial CreateTicketTypeCommand ToCommand(this CreateTicketTypeRequest request, Guid eventId);

    public static partial UpdateTicketTypeCommand ToCommand(this UpdateTicketTypeRequest request, Guid eventId, Guid id);

    /// <summary>Parses the <c>sort</c> value (<c>-</c> prefix = descending) into the allow-listed field.</summary>
    public static ListTicketTypesQuery ToQuery(this ListTicketTypesRequest request, Guid eventId)
    {
        ArgumentNullException.ThrowIfNull(request);

        var sort = string.IsNullOrEmpty(request.Sort) ? ListTicketTypesRequest.DefaultSort : request.Sort;
        var descending = sort.StartsWith('-');
        var field = Enum.Parse<TicketTypeSortField>(descending ? sort[1..] : sort, ignoreCase: true);

        return new ListTicketTypesQuery(eventId, request.Page, request.PageSize, field, descending);
    }
}
