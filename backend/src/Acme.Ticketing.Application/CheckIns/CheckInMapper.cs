using Acme.Ticketing.Domain.CheckIns;
using Acme.Ticketing.Domain.Orders;

namespace Acme.Ticketing.Application.CheckIns;

/// <summary>
/// Entity and read row → response mapping (A03, API-08). Written out rather than generated: every response is a dedicated
/// record, and none ever includes the tenant, the buyer, the order or the full ticket code.
/// </summary>
public static class CheckInMapper
{
    public static CheckInResponse ToResponse(this CheckIn checkIn, string eventTitle)
    {
        ArgumentNullException.ThrowIfNull(checkIn);
        return new CheckInResponse(
            checkIn.Id,
            checkIn.EventId,
            eventTitle,
            checkIn.TicketId,
            checkIn.TicketTypeName,
            checkIn.CheckedInAt,
            checkIn.Gate,
            checkIn.StaffName);
    }

    /// <summary>"Checked in" wins over "void" (data-model.md "Ticket derived state").</summary>
    public static TicketLookupResponse ToResponse(this TicketLookupRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row.CheckedInAt is { } at)
        {
            return new TicketLookupResponse(
                TicketLookupStatus.CheckedIn,
                row.EventId,
                row.EventTitle,
                row.TicketTypeName,
                new TicketLookupCheckInResponse(at, row.Gate, row.StaffName));
        }

        var status = row.Status == TicketStatus.Void ? TicketLookupStatus.Void : TicketLookupStatus.Valid;
        return new TicketLookupResponse(status, row.EventId, row.EventTitle, row.TicketTypeName, null);
    }

    /// <summary>The summary with its total as the sum of the groups, so <c>Issued = CheckedIn + NotYet</c> everywhere.</summary>
    public static AttendanceResponse ToResponse(this IReadOnlyList<AttendanceRow> rows, Guid eventId)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var groups = rows
            .Select(r => new AttendanceTicketTypeResponse(r.TicketTypeId, r.TicketTypeName, r.Issued, r.CheckedIn, r.NotYet))
            .ToList();
        return new AttendanceResponse(
            eventId,
            groups.Sum(g => g.Issued),
            groups.Sum(g => g.CheckedIn),
            groups.Sum(g => g.NotYet),
            groups);
    }
}
