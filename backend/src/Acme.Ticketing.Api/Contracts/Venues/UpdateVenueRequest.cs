using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Domain.Venues;
using FluentValidation;

namespace Acme.Ticketing.Api.Contracts.Venues;

/// <summary>
/// Body of <c>PUT /api/v1/venues/{id}</c>: replaces every editable field (contracts/venues-api.md Update).
/// <see cref="Version"/> is nullable so a missing value is a field error, not a default of 0.
/// </summary>
public sealed record UpdateVenueRequest(
    string? Name,
    string? AddressLine1,
    string? AddressLine2,
    string? City,
    string? Region,
    string? PostalCode,
    string? Country,
    string? TimeZone,
    int? Capacity,
    long? Version);

/// <summary>Create's field rules plus a required version.</summary>
public sealed class UpdateVenueRequestValidator : AbstractValidator<UpdateVenueRequest>
{
    public UpdateVenueRequestValidator(ITimeZoneCatalog timeZones)
    {
        RuleFor(r => r.Name).RequiredText("Name", Venue.NameMaxLength);
        RuleFor(r => r.AddressLine1).RequiredText("Address line 1", Venue.AddressLineMaxLength);
        RuleFor(r => r.AddressLine2).OptionalText("Address line 2", Venue.AddressLineMaxLength);
        RuleFor(r => r.City).RequiredText("City", Venue.CityMaxLength);
        RuleFor(r => r.Region).OptionalText("Region", Venue.RegionMaxLength);
        RuleFor(r => r.PostalCode).OptionalText("Postal code", Venue.PostalCodeMaxLength);
        RuleFor(r => r.Country).ValidCountry();
        RuleFor(r => r.TimeZone).ValidTimeZone(timeZones);
        RuleFor(r => r.Capacity).ValidCapacity();
        RuleFor(r => r.Version)
            .NotNull().WithMessage("Version is required: send the version you last read.")
            .GreaterThan(0).WithMessage("Version must be a positive number.");
    }
}
