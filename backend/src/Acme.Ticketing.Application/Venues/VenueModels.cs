namespace Acme.Ticketing.Application.Venues;

/// <summary>Input for <see cref="IVenueService.CreateAsync"/>.</summary>
public sealed record CreateVenueCommand(
    string Name,
    string AddressLine1,
    string? AddressLine2,
    string City,
    string? Region,
    string? PostalCode,
    string Country,
    string TimeZone,
    int Capacity);

/// <summary>Input for <see cref="IVenueService.UpdateAsync"/>: a full replace guarded by the version the caller last saw.</summary>
public sealed record UpdateVenueCommand(
    Guid Id,
    string Name,
    string AddressLine1,
    string? AddressLine2,
    string City,
    string? Region,
    string? PostalCode,
    string Country,
    string TimeZone,
    int Capacity,
    long Version);

/// <summary>A venue as returned by the API. It never contains the owning organizer (API-08).</summary>
public sealed record VenueResponse(
    Guid Id,
    string Name,
    string AddressLine1,
    string? AddressLine2,
    string City,
    string? Region,
    string? PostalCode,
    string Country,
    string TimeZone,
    int Capacity,
    long Version,
    DateTimeOffset CreatedAt,
    string CreatedBy,
    DateTimeOffset UpdatedAt,
    string UpdatedBy);
