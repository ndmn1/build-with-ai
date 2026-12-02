using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.TicketTypes;
using FluentValidation;
using Microsoft.AspNetCore.Mvc;

namespace Acme.Ticketing.Api.Contracts.TicketTypes;

/// <summary>Query string of <c>GET /api/v1/events/{eventId}/ticket-types</c> (contracts/ticket-types-api.md List).</summary>
public sealed class ListTicketTypesRequest
{
    public const string DefaultSort = "price";

    public static readonly IReadOnlyList<string> SortFields = ["price", "name", "salesStartsAt", "createdAt"];

    /// <summary>1-based page number.</summary>
    [FromQuery(Name = "page")]
    public int Page { get; set; } = 1;

    /// <summary>Items per page, 1–100.</summary>
    [FromQuery(Name = "pageSize")]
    public int PageSize { get; set; } = PageRequest.DefaultPageSize;

    /// <summary><c>price</c>, <c>name</c>, <c>salesStartsAt</c> or <c>createdAt</c>; prefix with <c>-</c> for descending.</summary>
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

public sealed class ListTicketTypesRequestValidator : AbstractValidator<ListTicketTypesRequest>
{
    public ListTicketTypesRequestValidator()
    {
        RuleFor(r => r.Page).GreaterThanOrEqualTo(1).WithMessage("Page must be 1 or more.");
        RuleFor(r => r.PageSize)
            .InclusiveBetween(1, PageRequest.MaxPageSize)
            .WithMessage($"Page size must be between 1 and {PageRequest.MaxPageSize}.");
        RuleFor(r => r.Sort)
            .Must(ListTicketTypesRequest.IsValidSort)
            .WithMessage($"Sort must be one of: {string.Join(", ", ListTicketTypesRequest.SortFields)}, optionally prefixed with '-' for descending.");
    }
}

/// <summary>
/// The documented shape of the ticket type list response: the usual envelope, whose <c>meta</c> adds
/// <c>ticketsOffered</c> (research R47). OpenAPI only; the envelope filter builds the actual response.
/// </summary>
public sealed record TicketTypeListEnvelope(IReadOnlyList<TicketTypeResponse> Data, TicketTypeListEnvelopeMeta Meta);

/// <summary>Paging fields plus the tickets all the event's ticket types offer, whatever the page.</summary>
public sealed record TicketTypeListEnvelopeMeta(int Page, int PageSize, int TotalCount, int TotalPages, long TicketsOffered);
