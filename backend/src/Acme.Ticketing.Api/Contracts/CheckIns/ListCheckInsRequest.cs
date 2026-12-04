using Acme.Ticketing.Application.CheckIns;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Domain.CheckIns;
using FluentValidation;
using Microsoft.AspNetCore.Mvc;

namespace Acme.Ticketing.Api.Contracts.CheckIns;

/// <summary>Query string of <c>GET /api/v1/events/{eventId}/check-ins</c> (contracts/check-ins-api.md "list").</summary>
public sealed class ListCheckInsRequest
{
    /// <summary>The opaque <c>meta.nextCursor</c> of the previous page.</summary>
    [FromQuery(Name = "cursor")]
    public string? Cursor { get; set; }

    /// <summary>Items per page, 1–100 (default 20).</summary>
    [FromQuery(Name = "pageSize")]
    public int PageSize { get; set; } = ListCheckInsCommand.DefaultPageSize;

    /// <summary>Exact gate, ignoring case.</summary>
    [FromQuery(Name = "gate")]
    public string? Gate { get; set; }

    /// <summary>Exact identifier of the staff member who checked in.</summary>
    [FromQuery(Name = "staffId")]
    public string? StaffId { get; set; }

    /// <summary>Checked in at or after this time (UTC, inclusive).</summary>
    [FromQuery(Name = "from")]
    public DateTimeOffset? From { get; set; }

    /// <summary>Checked in at or before this time (UTC, inclusive).</summary>
    [FromQuery(Name = "to")]
    public DateTimeOffset? To { get; set; }
}

public sealed class ListCheckInsRequestValidator : AbstractValidator<ListCheckInsRequest>
{
    public ListCheckInsRequestValidator()
    {
        RuleFor(r => r.PageSize)
            .InclusiveBetween(1, ListCheckInsCommand.MaxPageSize)
            .WithMessage($"Page size must be between 1 and {ListCheckInsCommand.MaxPageSize}.");
        RuleFor(r => r.Cursor)
            .Must(cursor => cursor is null || CursorCodec.TryDecode(cursor, out _, out _))
            .WithMessage("The cursor is not valid.");
        RuleFor(r => r.Gate)
            .Must(gate => gate is null || gate.Trim().Length <= CheckIn.GateMaxLength)
            .WithMessage(CheckIn.GateTooLongMessage);
        RuleFor(r => r.StaffId)
            .Must(staffId => staffId is null || staffId.Trim().Length <= CheckIn.StaffIdMaxLength)
            .WithMessage($"Staff ID must be at most {CheckIn.StaffIdMaxLength} characters.");
        RuleFor(r => r.From)
            .Must((request, from) => from is null || request.To is null || from <= request.To)
            .WithMessage("from must not be after to.");
    }
}
