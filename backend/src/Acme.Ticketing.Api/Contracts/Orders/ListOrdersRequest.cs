using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Domain.Orders;
using FluentValidation;
using Microsoft.AspNetCore.Mvc;

namespace Acme.Ticketing.Api.Contracts.Orders;

/// <summary>Query string of <c>GET /api/v1/orders</c> (contracts/orders-api.md "List").</summary>
public sealed class ListOrdersRequest
{
    public static readonly IReadOnlyList<string> Statuses = ["awaitingPayment", "paid", "cancelled", "expired", "refunded"];

    public static readonly IReadOnlyList<string> SortFields = ["placedAt", "total"];

    public static readonly IReadOnlyList<string> SortDirections = ["asc", "desc"];

    /// <summary>1-based page number.</summary>
    [FromQuery(Name = "page")]
    public int Page { get; set; } = 1;

    /// <summary>Items per page, 1–100.</summary>
    [FromQuery(Name = "pageSize")]
    public int PageSize { get; set; } = PageRequest.DefaultPageSize;

    /// <summary>Only orders for this event.</summary>
    [FromQuery(Name = "eventId")]
    public Guid? EventId { get; set; }

    /// <summary>Only orders with a line of this ticket type.</summary>
    [FromQuery(Name = "ticketTypeId")]
    public Guid? TicketTypeId { get; set; }

    /// <summary>The effective status: <c>awaitingPayment</c>, <c>paid</c>, <c>cancelled</c>, <c>expired</c> or <c>refunded</c>.</summary>
    [FromQuery(Name = "status")]
    public string? Status { get; set; }

    /// <summary>The buyer's email address, matched exactly, ignoring case.</summary>
    [FromQuery(Name = "buyerEmail")]
    public string? BuyerEmail { get; set; }

    /// <summary>Placed at or after this time (with <c>Z</c> or an offset).</summary>
    [FromQuery(Name = "placedFrom")]
    public DateTimeOffset? PlacedFrom { get; set; }

    /// <summary>Placed before this time (with <c>Z</c> or an offset).</summary>
    [FromQuery(Name = "placedTo")]
    public DateTimeOffset? PlacedTo { get; set; }

    /// <summary><c>placedAt</c> (default) or <c>total</c>; ties are broken by ID in the same direction.</summary>
    [FromQuery(Name = "sortBy")]
    public string? SortBy { get; set; } = "placedAt";

    /// <summary><c>asc</c> or <c>desc</c> (default).</summary>
    [FromQuery(Name = "sortDirection")]
    public string? SortDirection { get; set; } = "desc";
}

public sealed class ListOrdersRequestValidator : AbstractValidator<ListOrdersRequest>
{
    public ListOrdersRequestValidator()
    {
        RuleFor(r => r.Page).GreaterThanOrEqualTo(1).WithMessage("Page must be 1 or more.");
        RuleFor(r => r.PageSize)
            .InclusiveBetween(1, PageRequest.MaxPageSize)
            .WithMessage($"Page size must be between 1 and {PageRequest.MaxPageSize}.");
        RuleFor(r => r.Status)
            .Must(status => status is null || OrderEnumText.TryParseApiStatus(status, out _))
            .WithMessage($"Status must be one of: {string.Join(", ", ListOrdersRequest.Statuses)}.");
        RuleFor(r => r.BuyerEmail)
            .Must(email => email is null || email.Trim().Length is >= 1 and <= Order.BuyerEmailMaxLength)
            .WithMessage($"Buyer email must be 1 to {Order.BuyerEmailMaxLength} characters.");
        RuleFor(r => r.SortBy)
            .Must(sort => sort is null || ListOrdersRequest.SortFields.Contains(sort, StringComparer.Ordinal))
            .WithMessage($"sortBy must be one of: {string.Join(", ", ListOrdersRequest.SortFields)}.");
        RuleFor(r => r.SortDirection)
            .Must(direction => direction is null || ListOrdersRequest.SortDirections.Contains(direction, StringComparer.Ordinal))
            .WithMessage($"sortDirection must be one of: {string.Join(", ", ListOrdersRequest.SortDirections)}.");
        RuleFor(r => r.PlacedFrom)
            .Must((request, from) => from is null || request.PlacedTo is null || from < request.PlacedTo)
            .WithMessage("placedFrom must be before placedTo.");
    }
}
