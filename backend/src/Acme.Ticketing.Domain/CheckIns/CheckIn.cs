using System.Globalization;
using Acme.Ticketing.Domain.Audit;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.DomainEvents;

namespace Acme.Ticketing.Domain.CheckIns;

/// <summary>
/// The one use of one ticket to enter one event (data-model.md "CheckIn", feature 006 research R82). Created only by
/// <see cref="Record"/>, never updated or deleted: no method changes it and a database trigger refuses it (research R92).
/// "Checked in" is derived from this record and is never written to the ticket. The event, the ticket type and the staff
/// member are copied at check-in time, so later changes don't rewrite history. Tenant, audit, version and actor fields are
/// written by persistence only.
/// </summary>
public sealed class CheckIn : Entity, ITenantOwned, IRecordsAuditEvents, IRaisesDomainEvents
{
    public const string ItemType = "check-in";

    public const string AdmittedAction = "check-in.admitted";

    public const int GateMaxLength = 100;

    public const int StaffIdMaxLength = 100;

    public const int StaffNameMaxLength = 200;

    public const int TicketTypeNameMaxLength = 200;

    public const string GateTooLongMessage = "Gate must be at most 100 characters.";

    private readonly List<PendingAuditEntry> _pendingAuditEntries = [];
    private readonly List<DomainEvent> _pendingDomainEvents = [];

    private CheckIn()
    {
    }

    public Guid TenantId { get; private set; }

    public Guid EventId { get; private set; }

    public Guid TicketId { get; private set; }

    /// <summary>The ticket type at the time; <see langword="null"/> if it was deleted since.</summary>
    public Guid? TicketTypeId { get; private set; }

    public string TicketTypeName { get; private set; } = string.Empty;

    public DateTimeOffset CheckedInAt { get; private set; }

    /// <summary>The trimmed gate, or <see langword="null"/> for none.</summary>
    public string? Gate { get; private set; }

    /// <summary>The identifier claim of the staff member who scanned.</summary>
    public string StaffId { get; private set; } = string.Empty;

    /// <summary>The staff member's display name at the time (trimmed, cut to its limit), or <see langword="null"/>.</summary>
    public string? StaffName { get; private set; }

    string IRecordsAuditEvents.AuditItemType => ItemType;

    IReadOnlyList<PendingAuditEntry> IRecordsAuditEvents.PendingAuditEntries => _pendingAuditEntries.AsReadOnly();

    void IRecordsAuditEvents.ClearPendingAuditEntries() => _pendingAuditEntries.Clear();

    IReadOnlyList<DomainEvent> IRaisesDomainEvents.PendingDomainEvents => _pendingDomainEvents.AsReadOnly();

    void IRaisesDomainEvents.ClearPendingDomainEvents() => _pendingDomainEvents.Clear();

    /// <summary>
    /// Records the admission of <paramref name="ticketId"/> to <paramref name="eventId"/> at <paramref name="at"/>. The
    /// gate is trimmed and a blank one is stored as none; one over 100 characters is refused (field <c>gate</c>). The ids
    /// and the staff id must be present. Queues the audit entry <c>check-in.admitted</c> with the changes
    /// <c>ticketId</c>, <c>eventId</c> and <c>gate</c> (left out when none), and never the ticket code.
    /// </summary>
    public static CheckIn Record(
        Guid eventId,
        Guid ticketId,
        Guid? ticketTypeId,
        string ticketTypeName,
        DateTimeOffset at,
        string? gate,
        string staffId,
        string? staffName)
    {
        if (eventId == Guid.Empty)
        {
            throw new ArgumentException("An event is required.", nameof(eventId));
        }

        if (ticketId == Guid.Empty)
        {
            throw new ArgumentException("A ticket is required.", nameof(ticketId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(staffId);
        ArgumentNullException.ThrowIfNull(ticketTypeName);

        var trimmedGate = string.IsNullOrWhiteSpace(gate) ? null : gate.Trim();
        if (trimmedGate is { Length: > GateMaxLength })
        {
            throw new DomainValidationException(Fields.Gate, GateTooLongMessage);
        }

        var name = string.IsNullOrWhiteSpace(staffName) ? null : staffName.Trim();
        if (name is { Length: > StaffNameMaxLength })
        {
            name = name[..StaffNameMaxLength];
        }

        var typeName = ticketTypeName.Trim();
        if (typeName.Length > TicketTypeNameMaxLength)
        {
            typeName = typeName[..TicketTypeNameMaxLength];
        }

        var staff = staffId.Trim();
        var checkIn = new CheckIn
        {
            EventId = eventId,
            TicketId = ticketId,
            TicketTypeId = ticketTypeId,
            TicketTypeName = typeName,
            CheckedInAt = UtcMicroseconds(at),
            Gate = trimmedGate,
            StaffId = staff.Length > StaffIdMaxLength ? staff[..StaffIdMaxLength] : staff,
            StaffName = name,
        };

        List<AuditChange> changes =
        [
            new(Fields.TicketId, null, ticketId.ToString("D", CultureInfo.InvariantCulture)),
            new(Fields.EventId, null, eventId.ToString("D", CultureInfo.InvariantCulture)),
        ];
        if (trimmedGate is not null)
        {
            changes.Add(new AuditChange(Fields.Gate, null, trimmedGate));
        }

        checkIn._pendingAuditEntries.Add(new PendingAuditEntry(AdmittedAction, changes, BySystem: false));
        checkIn._pendingDomainEvents.Add(new CheckInAdmitted(checkIn.CheckedInAt, eventId, ticketId, ticketTypeId));
        return checkIn;
    }

    /// <summary>camelCase field names, matching the API's error keys and audit change fields.</summary>
    public static class Fields
    {
        public const string TicketId = "ticketId";

        public const string EventId = "eventId";

        public const string Gate = "gate";

        public const string TicketCode = "ticketCode";
    }
}
