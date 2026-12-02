using Acme.Ticketing.Api.Contracts.Venues;
using Acme.Ticketing.Application.Venues;
using Riok.Mapperly.Abstractions;

namespace Acme.Ticketing.Api.Mapping;

/// <summary>
/// Request DTO → command/query mapping (API-08). Runs after validation, so required values are present.
/// </summary>
[Mapper(ThrowOnMappingNullMismatch = true)]
public static partial class VenuesApiMapper
{
    public static partial CreateVenueCommand ToCommand(this CreateVenueRequest request);

    public static partial UpdateVenueCommand ToCommand(this UpdateVenueRequest request, Guid id);

    /// <summary>Parses the <c>sort</c> value (<c>-</c> prefix = descending) into the allow-listed field.</summary>
    public static ListVenuesQuery ToQuery(this ListVenuesRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var sort = string.IsNullOrEmpty(request.Sort) ? ListVenuesRequest.DefaultSort : request.Sort;
        var descending = sort.StartsWith('-');
        var field = Enum.Parse<VenueSortField>(descending ? sort[1..] : sort, ignoreCase: true);

        return new ListVenuesQuery(
            request.Page,
            request.PageSize,
            string.IsNullOrWhiteSpace(request.Name) ? null : request.Name.Trim(),
            string.IsNullOrWhiteSpace(request.City) ? null : request.City.Trim(),
            string.IsNullOrWhiteSpace(request.Country) ? null : request.Country.Trim(),
            field,
            descending);
    }
}
