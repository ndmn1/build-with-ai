using Acme.Ticketing.Application.Common;
using FluentValidation;
using Microsoft.AspNetCore.Mvc;

namespace Acme.Ticketing.Api.Contracts.Orders;

/// <summary>Query string of <c>GET /api/v1/me/orders</c> (contracts/my-orders-api.md "List"): paging only.</summary>
public sealed class ListMyOrdersRequest
{
    /// <summary>1-based page number.</summary>
    [FromQuery(Name = "page")]
    public int Page { get; set; } = 1;

    /// <summary>Items per page, 1–100.</summary>
    [FromQuery(Name = "pageSize")]
    public int PageSize { get; set; } = PageRequest.DefaultPageSize;
}

public sealed class ListMyOrdersRequestValidator : AbstractValidator<ListMyOrdersRequest>
{
    public ListMyOrdersRequestValidator()
    {
        RuleFor(r => r.Page).GreaterThanOrEqualTo(1).WithMessage("Page must be 1 or more.");
        RuleFor(r => r.PageSize)
            .InclusiveBetween(1, PageRequest.MaxPageSize)
            .WithMessage($"Page size must be between 1 and {PageRequest.MaxPageSize}.");
    }
}
