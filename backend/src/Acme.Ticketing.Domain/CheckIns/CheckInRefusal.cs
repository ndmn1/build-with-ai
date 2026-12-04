namespace Acme.Ticketing.Domain.CheckIns;

/// <summary>Why a scan was refused (data-model.md "Check-in refusal"). In the order of FR-502: the first that applies wins.</summary>
public enum CheckInRefusalReason
{
    /// <summary>The code is malformed, unknown, or belongs to another organizer: nothing is said about any ticket.</summary>
    CodeNotRecognized,

    /// <summary>The event was deleted, or now is outside its check-in period.</summary>
    NotOpen,

    /// <summary>The ticket is for another event of the organizer.</summary>
    WrongEvent,

    /// <summary>The ticket already has a check-in.</summary>
    AlreadyCheckedIn,

    /// <summary>The ticket was voided by a refund and was never checked in.</summary>
    TicketVoid,
}

/// <summary>
/// A scan the service refuses (feature 006 research R84, R85). It is an expected outcome, not a fault: the API answers
/// 404 for <see cref="CheckInRefusalReason.CodeNotRecognized"/> and 422 for the others, never 409, so the request key can
/// replay the refusal. Each reason carries only what door staff need; the factory methods set exactly those members.
/// </summary>
public sealed class CheckInRefusedException : Exception
{
    public CheckInRefusedException()
        : this(CheckInRefusalReason.CodeNotRecognized, "The ticket code was not recognized.")
    {
    }

    public CheckInRefusedException(string message)
        : this(CheckInRefusalReason.CodeNotRecognized, message)
    {
    }

    public CheckInRefusedException(string message, Exception innerException)
        : base(message, innerException)
    {
        Reason = CheckInRefusalReason.CodeNotRecognized;
    }

    private CheckInRefusedException(CheckInRefusalReason reason, string message)
        : base(message)
    {
        Reason = reason;
    }

    public CheckInRefusalReason Reason { get; }

    /// <summary>The event of a <see cref="CheckInRefusalReason.NotOpen"/> refusal.</summary>
    public Guid? EventId { get; private init; }

    public DateTimeOffset? OpensAt { get; private init; }

    public DateTimeOffset? ClosesAt { get; private init; }

    /// <summary>True when the event was deleted; the period members are then absent.</summary>
    public bool EventDeleted { get; private init; }

    public Guid? TicketEventId { get; private init; }

    public string? TicketEventTitle { get; private init; }

    public DateTimeOffset? CheckedInAt { get; private init; }

    public string? Gate { get; private init; }

    public string? StaffName { get; private init; }

    public static CheckInRefusedException CodeNotRecognized() =>
        new(CheckInRefusalReason.CodeNotRecognized, "The ticket code was not recognized.");

    public static CheckInRefusedException EventDeletedRefusal(Guid eventId) =>
        new(CheckInRefusalReason.NotOpen, "Check-in is not open: the event was deleted.") { EventId = eventId, EventDeleted = true };

    public static CheckInRefusedException NotOpen(Guid eventId, DateTimeOffset opensAt, DateTimeOffset closesAt) =>
        new(CheckInRefusalReason.NotOpen, "Check-in is not open for this event now.")
        {
            EventId = eventId,
            OpensAt = opensAt,
            ClosesAt = closesAt,
        };

    public static CheckInRefusedException WrongEvent(Guid ticketEventId, string ticketEventTitle) =>
        new(CheckInRefusalReason.WrongEvent, "This ticket is for a different event.")
        {
            TicketEventId = ticketEventId,
            TicketEventTitle = ticketEventTitle,
        };

    public static CheckInRefusedException AlreadyCheckedIn(DateTimeOffset checkedInAt, string? gate, string? staffName) =>
        new(CheckInRefusalReason.AlreadyCheckedIn, "This ticket was already checked in.")
        {
            CheckedInAt = checkedInAt,
            Gate = gate,
            StaffName = staffName,
        };

    public static CheckInRefusedException TicketVoid() =>
        new(CheckInRefusalReason.TicketVoid, "This ticket is void.");
}
