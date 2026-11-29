using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Domain.Events;
using FluentValidation;

namespace Acme.Ticketing.Api.Contracts.Events;

/// <summary>Query string of <c>GET /api/v1/events</c> (contracts/events-api.md List).</summary>
public sealed class ListEventsRequest
{
    public const string DefaultSort = "startsAt";

    public static readonly IReadOnlyList<string> SortFields = ["title", "startsAt", "createdAt"];

    /// <summary>1-based page number.</summary>
    public int Page { get; set; } = 1;

    /// <summary>Items per page, 1–100.</summary>
    public int PageSize { get; set; } = PageRequest.DefaultPageSize;

    /// <summary>Case-insensitive "contains" filter on the title.</summary>
    public string? Title { get; set; }

    /// <summary>Inclusive lower bound on the start (with <c>Z</c> or an offset).</summary>
    public DateTimeOffset? StartsFrom { get; set; }

    /// <summary>Inclusive upper bound on the start (with <c>Z</c> or an offset).</summary>
    public DateTimeOffset? StartsTo { get; set; }

    /// <summary><c>title</c>, <c>startsAt</c> or <c>createdAt</c>; prefix with <c>-</c> for descending.</summary>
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

public sealed class ListEventsRequestValidator : AbstractValidator<ListEventsRequest>
{
    public ListEventsRequestValidator()
    {
        RuleFor(r => r.Page).GreaterThanOrEqualTo(1).WithMessage("Page must be 1 or more.");
        RuleFor(r => r.PageSize)
            .InclusiveBetween(1, PageRequest.MaxPageSize)
            .WithMessage($"Page size must be between 1 and {PageRequest.MaxPageSize}.");
        RuleFor(r => r.Title)
            .Must(title => title is null || title.Trim().Length <= Event.TitleMaxLength)
            .WithMessage($"Title filter must be at most {Event.TitleMaxLength} characters.");
        RuleFor(r => r.Sort)
            .Must(ListEventsRequest.IsValidSort)
            .WithMessage($"Sort must be one of: {string.Join(", ", ListEventsRequest.SortFields)}, optionally prefixed with '-' for descending.");
        RuleFor(r => r.StartsFrom)
            .Must((request, from) => from is null || request.StartsTo is null || from <= request.StartsTo)
            .WithMessage("startsFrom must be on or before startsTo.");
    }
}
