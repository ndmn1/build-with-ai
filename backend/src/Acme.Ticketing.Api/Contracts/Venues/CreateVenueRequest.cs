using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Domain.Reference;
using Acme.Ticketing.Domain.Venues;
using FluentValidation;

namespace Acme.Ticketing.Api.Contracts.Venues;

/// <summary>
/// Body of <c>POST /api/v1/venues</c> (contracts/venues-api.md Create). Members are nullable so a missing value is
/// reported by the validator as a field error. Any other property in the body is ignored.
/// </summary>
public sealed record CreateVenueRequest(
    string? Name,
    string? AddressLine1,
    string? AddressLine2,
    string? City,
    string? Region,
    string? PostalCode,
    string? Country,
    string? TimeZone,
    int? Capacity);

public sealed class CreateVenueRequestValidator : AbstractValidator<CreateVenueRequest>
{
    public CreateVenueRequestValidator(ITimeZoneCatalog timeZones)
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
    }
}

/// <summary>Field rules shared by the venue requests; the domain enforces the same rules again (API-04).</summary>
internal static class VenueFieldRules
{
    public static IRuleBuilderOptions<T, string?> RequiredText<T>(this IRuleBuilder<T, string?> rule, string label, int maxLength) =>
        rule
            .Must(value => !string.IsNullOrWhiteSpace(value)).WithMessage($"{label} is required.")
            .Must(value => value is null || value.Trim().Length <= maxLength)
            .WithMessage($"{label} must be at most {maxLength} characters.");

    public static IRuleBuilderOptions<T, string?> OptionalText<T>(this IRuleBuilder<T, string?> rule, string label, int maxLength) =>
        rule
            .Must(value => value is null || value.Trim().Length <= maxLength)
            .WithMessage($"{label} must be at most {maxLength} characters.");

    public static IRuleBuilderOptions<T, string?> ValidCountry<T>(this IRuleBuilder<T, string?> rule) =>
        rule.Must(country => CountryCodes.TryNormalize(country, out _)).WithMessage(Venue.CountryMessage);

    public static IRuleBuilderOptions<T, string?> ValidTimeZone<T>(this IRuleBuilder<T, string?> rule, ITimeZoneCatalog timeZones)
    {
        ArgumentNullException.ThrowIfNull(timeZones);
        return rule.Must(timeZone => timeZones.TryGetCanonicalId(timeZone, out _)).WithMessage(Venue.TimeZoneMessage);
    }

    public static IRuleBuilderOptions<T, int?> ValidCapacity<T>(this IRuleBuilder<T, int?> rule) =>
        rule.Must(capacity => capacity is >= Venue.MinCapacity and <= Venue.MaxCapacity).WithMessage(Venue.CapacityMessage);
}
