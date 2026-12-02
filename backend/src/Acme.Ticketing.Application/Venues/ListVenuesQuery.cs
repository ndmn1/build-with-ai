namespace Acme.Ticketing.Application.Venues;

/// <summary>The allow-listed sort fields for the venue list (API-09, FR-205).</summary>
public enum VenueSortField
{
    Name,
    City,
    CreatedAt,
}

/// <summary>
/// Input for <see cref="IVenueService.ListAsync"/>: one page, optional filters (name contains, city and country
/// exact, all ignoring case) and one sort field. Every order is tie-broken by ID ascending.
/// </summary>
public sealed record ListVenuesQuery(
    int Page,
    int PageSize,
    string? Name,
    string? City,
    string? Country,
    VenueSortField SortField,
    bool SortDescending);
