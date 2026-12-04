using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Domain.CheckIns;
using Acme.Ticketing.Domain.Common;

namespace Acme.Ticketing.Application.CheckIns;

/// <summary>The read side of check-in: history, attendance and ticket lookup. None of them changes anything.</summary>
public interface ICheckInQueryService
{
    Task<CursorPage<CheckInListItemResponse>> ListAsync(ListCheckInsCommand command, CancellationToken cancellationToken);

    Task<AttendanceResponse> GetAttendanceAsync(Guid eventId, CancellationToken cancellationToken);

    Task<TicketLookupResponse> LookupAsync(Guid eventId, string? ticketCode, CancellationToken cancellationToken);
}

/// <summary>
/// Reads an event's check-ins (feature 006 research R88, R89). An unknown, deleted or another organizer's event is not found
/// (FR-515). The lookup answers a malformed, unknown or foreign code with the same refusal as a check-in and never returns
/// the buyer, the order or the full code (FR-523).
/// </summary>
public sealed class CheckInQueryService(ICheckInRepository checkIns) : ICheckInQueryService
{
    private const string EventResource = "event";

    public async Task<CursorPage<CheckInListItemResponse>> ListAsync(ListCheckInsCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var pageSize = command.PageSize <= 0 ? ListCheckInsCommand.DefaultPageSize : Math.Min(command.PageSize, ListCheckInsCommand.MaxPageSize);
        if (command.From is { } from && command.To is { } to && from > to)
        {
            throw new DomainValidationException("from", "from must not be after to.");
        }

        DateTimeOffset? cursorAt = null;
        Guid? cursorId = null;
        if (command.Cursor is not null)
        {
            if (!CursorCodec.TryDecode(command.Cursor, out var at, out var id))
            {
                throw new DomainValidationException("cursor", "The cursor is not valid.");
            }

            cursorAt = at;
            cursorId = id;
        }

        await EnsureEventAsync(command.EventId, cancellationToken);
        var rows = await checkIns.SearchAsync(
            new ListCheckInsQuery(
                command.EventId,
                pageSize,
                cursorAt,
                cursorId,
                string.IsNullOrWhiteSpace(command.Gate) ? null : command.Gate.Trim(),
                string.IsNullOrWhiteSpace(command.StaffId) ? null : command.StaffId.Trim(),
                command.From,
                command.To),
            cancellationToken);
        return CursorPage.From(rows, pageSize, row => (row.CheckedInAt, row.Id));
    }

    public async Task<AttendanceResponse> GetAttendanceAsync(Guid eventId, CancellationToken cancellationToken)
    {
        await EnsureEventAsync(eventId, cancellationToken);
        var rows = await checkIns.GetAttendanceAsync(eventId, cancellationToken);
        return rows.ToResponse(eventId);
    }

    public async Task<TicketLookupResponse> LookupAsync(Guid eventId, string? ticketCode, CancellationToken cancellationToken)
    {
        if (!TicketCodeFormat.TryNormalize(ticketCode, out var code))
        {
            throw CheckInRefusedException.CodeNotRecognized();
        }

        var row = await checkIns.LookupAsync(code, cancellationToken) ?? throw CheckInRefusedException.CodeNotRecognized();
        await EnsureEventAsync(eventId, cancellationToken);
        return row.ToResponse();
    }

    private async Task EnsureEventAsync(Guid eventId, CancellationToken cancellationToken)
    {
        if (await checkIns.FindEventAsync(eventId, cancellationToken) is not { IsDeleted: false })
        {
            throw NotFoundException.For(EventResource, eventId);
        }
    }
}
