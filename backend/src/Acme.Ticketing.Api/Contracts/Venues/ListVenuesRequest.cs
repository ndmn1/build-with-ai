using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Domain.Venues;
using FluentValidation;
using Microsoft.AspNetCore.Mvc;

namespace Acme.Ticketing.Api.Contracts.Venues;

/// <summary>Query string of <c>GET /api/v1/venues</c> (contracts/venues-api.md List).</summary>
public sealed class ListVenuesRequest
{
    public const string DefaultSort = "name";

    public static readonly IReadOnlyList<string> SortFields = ["name", "city", "createdAt"];

    /// <summary>1-based page number.</summary>
    [FromQuery(Name = "page")]
    public int Page { get; set; } = 1;

    /// <summary>Items per page, 1–100.</summary>
    [FromQuery(Name = "pageSize")]
    public int PageSize { get; set; } = PageRequest.DefaultPageSize;

    /// <summary>Case-insensitive "contains" filter on the name.</summary>
    [FromQuery(Name = "name")]
    public string? Name { get; set; }

    /// <summary>Case-insensitive exact match on the city.</summary>
    [FromQuery(Name = "city")]
    public string? City { get; set; }

    /// <summary>Two-letter country code, any case.</summary>
    [FromQuery(Name = "country")]
    public string? Country { get; set; }

    /// <summary><c>name</c>, <c>city</c> or <c>createdAt</c>; prefix with <c>-</c> for descending.</summary>
    [FromQuery(Name = "sort")]
    public string? Sort { get; set; } = DefaultSort;

    public static bool IsValidSort(string? sort)
    {
        if (string.IsNullOrEmpty(sort))
        {
            return true;
        }

        var field = sort.StartsWith('-') ? sort[1..] : sort;
        return SortFields.Contains(field, StringComparer.OrdinalIgnoreCase);
    }
}

public sealed class ListVenuesRequestValidator : AbstractValidator<ListVenuesRequest>
{
    public ListVenuesRequestValidator()
    {
        RuleFor(r => r.Page).GreaterThanOrEqualTo(1).WithMessage("Page must be 1 or more.");
        RuleFor(r => r.PageSize)
            .InclusiveBetween(1, PageRequest.MaxPageSize)
            .WithMessage($"Page size must be between 1 and {PageRequest.MaxPageSize}.");
        RuleFor(r => r.Name)
            .Must(name => name is null || name.Trim().Length <= Venue.NameMaxLength)
            .WithMessage($"Name filter must be at most {Venue.NameMaxLength} characters.");
        RuleFor(r => r.City)
            .Must(city => city is null || city.Trim().Length <= Venue.CityMaxLength)
            .WithMessage($"City filter must be at most {Venue.CityMaxLength} characters.");
        RuleFor(r => r.Country)
            .Must(country => country is null || (country.Trim().Length == Venue.CountryLength && country.Trim().All(char.IsAsciiLetter)))
            .WithMessage("Country filter must be a two-letter country code.");
        RuleFor(r => r.Sort)
            .Must(ListVenuesRequest.IsValidSort)
            .WithMessage($"Sort must be one of: {string.Join(", ", ListVenuesRequest.SortFields)}, optionally prefixed with '-' for descending.");
    }
}
