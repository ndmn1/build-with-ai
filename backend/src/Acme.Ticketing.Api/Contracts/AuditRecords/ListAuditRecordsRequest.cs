using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Domain.Audit;
using FluentValidation;
using Microsoft.AspNetCore.Mvc;

namespace Acme.Ticketing.Api.Contracts.AuditRecords;

/// <summary>Query string of <c>GET /api/v1/audit-records</c> (contracts/audit-records-api.md List).</summary>
public sealed class ListAuditRecordsRequest
{
    /// <summary>1-based page number.</summary>
    [FromQuery(Name = "page")]
    public int Page { get; set; } = 1;

    /// <summary>Records per page, 1–100.</summary>
    [FromQuery(Name = "pageSize")]
    public int PageSize { get; set; } = PageRequest.DefaultPageSize;

    /// <summary>Exact item type: <c>event</c>, <c>venue</c> or <c>ticket-type</c>.</summary>
    [FromQuery(Name = "itemType")]
    public string? ItemType { get; set; }

    /// <summary>Exact item ID: the history of one item.</summary>
    [FromQuery(Name = "itemId")]
    public Guid? ItemId { get; set; }

    /// <summary>Exact actor ID (<c>actor.id</c>): what one user did.</summary>
    [FromQuery(Name = "actorId")]
    public string? ActorId { get; set; }

    /// <summary>Exact action, for example <c>event.deleted</c>, <c>venue.updated</c> or <c>ticket-type.created</c>.</summary>
    [FromQuery(Name = "action")]
    public string? Action { get; set; }

    /// <summary>Records at or after this time (with <c>Z</c> or an offset).</summary>
    [FromQuery(Name = "occurredFrom")]
    public DateTimeOffset? OccurredFrom { get; set; }

    /// <summary>Records before this time (with <c>Z</c> or an offset); must be after <c>occurredFrom</c>.</summary>
    [FromQuery(Name = "occurredTo")]
    public DateTimeOffset? OccurredTo { get; set; }
}

public sealed class ListAuditRecordsRequestValidator : AbstractValidator<ListAuditRecordsRequest>
{
    public ListAuditRecordsRequestValidator()
    {
        RuleFor(r => r.Page).GreaterThanOrEqualTo(1).WithMessage("Page must be 1 or more.");
        RuleFor(r => r.PageSize)
            .InclusiveBetween(1, PageRequest.MaxPageSize)
            .WithMessage($"Page size must be between 1 and {PageRequest.MaxPageSize}.");
        RuleFor(r => r.ItemType)
            .MaximumLength(AuditRecord.ItemTypeMaxLength)
            .WithMessage($"itemType must be at most {AuditRecord.ItemTypeMaxLength} characters.");
        RuleFor(r => r.ActorId)
            .MaximumLength(AuditRecord.ActorIdMaxLength)
            .WithMessage($"actorId must be at most {AuditRecord.ActorIdMaxLength} characters.");
        RuleFor(r => r.Action)
            .MaximumLength(AuditRecord.ActionMaxLength)
            .WithMessage($"action must be at most {AuditRecord.ActionMaxLength} characters.");
        RuleFor(r => r.OccurredTo)
            .Must((request, to) => to is null || request.OccurredFrom is null || request.OccurredFrom < to)
            .WithMessage("occurredTo must be after occurredFrom.");
    }
}
