using System.Text.Json.Serialization;
using Acme.Ticketing.Domain.Orders;

namespace Acme.Ticketing.Application.CheckIns;

/// <summary>
/// The answer to an admitted scan (contracts/check-ins-api.md "201 Created"). No buyer, no order and no full ticket code
/// (API-08, FR-523).
/// </summary>
public sealed record CheckInResponse(
    Guid Id,
    Guid EventId,
    string EventTitle,
    Guid TicketId,
    string TicketTypeName,
    DateTimeOffset CheckedInAt,
    string? Gate,
    string? StaffName);

/// <summary>One row of an event's check-in history. Only the first 4 characters of the code.</summary>
public sealed record CheckInListItemResponse(
    Guid Id,
    Guid TicketId,
    string CodePrefix,
    string TicketTypeName,
    DateTimeOffset CheckedInAt,
    string? Gate,
    string StaffId,
    string? StaffName);

/// <summary>The attendance summary of one event (contracts/attendance-and-lookup-api.md). <c>Issued = CheckedIn + NotYet</c>.</summary>
public sealed record AttendanceResponse(
    Guid EventId,
    int Issued,
    int CheckedIn,
    int NotYet,
    IReadOnlyList<AttendanceTicketTypeResponse> TicketTypes);

/// <summary>One ticket type of the summary; <c>TicketTypeId</c> is null for a type that was deleted (its name stays).</summary>
public sealed record AttendanceTicketTypeResponse(Guid? TicketTypeId, string TicketTypeName, int Issued, int CheckedIn, int NotYet);

/// <summary>The state of a looked-up ticket (data-model.md "Ticket derived state").</summary>
public static class TicketLookupStatus
{
    public const string Valid = "valid";

    public const string Void = "void";

    public const string CheckedIn = "checkedIn";
}

/// <summary>
/// The answer to a ticket lookup: the ticket's own event (which may differ from the route's), its state and, when checked
/// in, the first check-in. Never the buyer, the order or the full code.
/// </summary>
public sealed record TicketLookupResponse(
    string Status,
    Guid EventId,
    string EventTitle,
    string TicketTypeName,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TicketLookupCheckInResponse? CheckIn);

public sealed record TicketLookupCheckInResponse(DateTimeOffset CheckedInAt, string? Gate, string? StaffName);

/// <summary>A ticket found by its code, with its ticket type and event (read untracked).</summary>
public sealed record TicketForCheckIn(Guid TicketId, Guid EventId, TicketStatus Status, Guid? TicketTypeId, string TicketTypeName);

/// <summary>The fields of an event the check-in rules need; found with the soft-delete filter off.</summary>
public sealed record CheckInEvent(Guid Id, string Title, DateTimeOffset StartsAt, DateTimeOffset EndsAt, bool IsDeleted);

/// <summary>A ticket with its event, derived state and first check-in, as the lookup reads it.</summary>
public sealed record TicketLookupRow(
    Guid TicketId,
    Guid EventId,
    string EventTitle,
    TicketStatus Status,
    string TicketTypeName,
    DateTimeOffset? CheckedInAt,
    string? Gate,
    string? StaffName);

/// <summary>Counts of one ticket type group, as read in one statement.</summary>
public sealed record AttendanceRow(Guid? TicketTypeId, string TicketTypeName, int Issued, int CheckedIn, int NotYet);
