using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Reference;

namespace Acme.Ticketing.Domain.Venues;

/// <summary>
/// A place where an organizer's events take place (data-model.md "Venue"). Created only through
/// <see cref="Create"/> and changed only through <see cref="Update"/>, which enforce the field rules. Hard
/// deleted (<c>D05</c>). Tenant, audit and version fields are written by persistence only; every create, update
/// and delete is audited (<see cref="IAuditable"/>).
/// </summary>
public sealed class Venue : Entity, ITenantOwned, IAuditable
{
    public const string ItemType = "venue";

    public const int NameMaxLength = 200;

    public const int AddressLineMaxLength = 200;

    public const int CityMaxLength = 100;

    public const int RegionMaxLength = 100;

    public const int PostalCodeMaxLength = 20;

    public const int CountryLength = 2;

    public const int TimeZoneMaxLength = 64;

    public const int MinCapacity = 1;

    public const int MaxCapacity = 1_000_000;

    private Venue()
    {
    }

    public Guid TenantId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string AddressLine1 { get; private set; } = string.Empty;

    public string? AddressLine2 { get; private set; }

    public string City { get; private set; } = string.Empty;

    public string? Region { get; private set; }

    public string? PostalCode { get; private set; }

    /// <summary>ISO 3166-1 alpha-2, upper-case.</summary>
    public string Country { get; private set; } = string.Empty;

    /// <summary>IANA time zone ID in the time zone database's spelling, resolved by the service before the domain.</summary>
    public string TimeZone { get; private set; } = string.Empty;

    public int Capacity { get; private set; }

    string IAuditable.AuditItemType => ItemType;

    /// <summary>Creates a venue. <paramref name="timeZone"/> must already be the canonical IANA ID.</summary>
    public static Venue Create(
        string name,
        string addressLine1,
        string? addressLine2,
        string city,
        string? region,
        string? postalCode,
        string country,
        string timeZone,
        int capacity)
    {
        var venue = new Venue();
        venue.Apply(Validate(name, addressLine1, addressLine2, city, region, postalCode, country, timeZone, capacity));
        return venue;
    }

    /// <summary>
    /// Replaces every editable field. Lowering the capacity is refused when <paramref name="eventsOverNewCapacity"/>
    /// current events at this venue offer more tickets than the new capacity (FR-206); the service counts them under
    /// the venue lock. Nothing changes if a rule is broken.
    /// </summary>
    public void Update(
        string name,
        string addressLine1,
        string? addressLine2,
        string city,
        string? region,
        string? postalCode,
        string country,
        string timeZone,
        int capacity,
        int eventsOverNewCapacity)
    {
        var values = Validate(name, addressLine1, addressLine2, city, region, postalCode, country, timeZone, capacity);
        if (values.Capacity < Capacity && eventsOverNewCapacity > 0)
        {
            throw new DomainValidationException(
                Fields.Capacity,
                $"{eventsOverNewCapacity} event(s) at this venue offer more tickets than the new capacity.");
        }

        Apply(values);
    }

    private void Apply(VenueValues values)
    {
        Name = values.Name;
        AddressLine1 = values.AddressLine1;
        AddressLine2 = values.AddressLine2;
        City = values.City;
        Region = values.Region;
        PostalCode = values.PostalCode;
        Country = values.Country;
        TimeZone = values.TimeZone;
        Capacity = values.Capacity;
    }

    private static VenueValues Validate(
        string name,
        string addressLine1,
        string? addressLine2,
        string city,
        string? region,
        string? postalCode,
        string country,
        string timeZone,
        int capacity)
    {
        var validName = Required(name, Fields.Name, "Name", NameMaxLength);
        var validAddressLine1 = Required(addressLine1, Fields.AddressLine1, "Address line 1", AddressLineMaxLength);
        var validAddressLine2 = Optional(addressLine2, Fields.AddressLine2, "Address line 2", AddressLineMaxLength);
        var validCity = Required(city, Fields.City, "City", CityMaxLength);
        var validRegion = Optional(region, Fields.Region, "Region", RegionMaxLength);
        var validPostalCode = Optional(postalCode, Fields.PostalCode, "Postal code", PostalCodeMaxLength);

        if (!CountryCodes.TryNormalize(country, out var validCountry))
        {
            throw new DomainValidationException(Fields.Country, CountryMessage);
        }

        var validTimeZone = Required(timeZone, Fields.TimeZone, "Time zone", TimeZoneMaxLength);

        if (capacity is < MinCapacity or > MaxCapacity)
        {
            throw new DomainValidationException(Fields.Capacity, CapacityMessage);
        }

        return new VenueValues(
            validName, validAddressLine1, validAddressLine2, validCity, validRegion, validPostalCode, validCountry, validTimeZone, capacity);
    }

    private static string Required(string? value, string field, string label, int maxLength)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            throw new DomainValidationException(field, $"{label} is required.");
        }

        return trimmed.Length <= maxLength
            ? trimmed
            : throw new DomainValidationException(field, $"{label} must be at most {maxLength} characters.");
    }

    private static string? Optional(string? value, string field, string label, int maxLength)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        return trimmed.Length <= maxLength
            ? trimmed
            : throw new DomainValidationException(field, $"{label} must be at most {maxLength} characters.");
    }

    /// <summary>Shared with the request validators, so both report the same text.</summary>
    public const string CountryMessage = "Country must be an ISO 3166-1 alpha-2 code, for example DE.";

    public const string TimeZoneMessage = "Time zone must be an IANA time zone ID, for example Europe/Berlin.";

    public const string CapacityMessage = "Capacity must be between 1 and 1000000.";

    private sealed record VenueValues(
        string Name,
        string AddressLine1,
        string? AddressLine2,
        string City,
        string? Region,
        string? PostalCode,
        string Country,
        string TimeZone,
        int Capacity);

    /// <summary>camelCase field names, matching the API's error keys.</summary>
    public static class Fields
    {
        public const string Name = "name";
        public const string AddressLine1 = "addressLine1";
        public const string AddressLine2 = "addressLine2";
        public const string City = "city";
        public const string Region = "region";
        public const string PostalCode = "postalCode";
        public const string Country = "country";
        public const string TimeZone = "timeZone";
        public const string Capacity = "capacity";
    }
}
