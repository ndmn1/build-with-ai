namespace Acme.Ticketing.Application.Audit;

/// <summary>
/// An audit record as returned by the API (contracts/audit-records-api.md). It never contains the organizer
/// (API-08) and never an email address (FR-114).
/// </summary>
public sealed record AuditRecordResponse(
    Guid Id,
    DateTimeOffset OccurredAt,
    AuditActorResponse Actor,
    string Action,
    string ItemType,
    Guid ItemId,
    string Outcome,
    string CorrelationId,
    IReadOnlyList<AuditChangeResponse> Changes);

/// <summary>Who made the change: the user identifier and the display name at the time, if the credential had one.</summary>
public sealed record AuditActorResponse(string Id, string? Name);

/// <summary>One changed field of an update, with old and new values in the API's text form.</summary>
public sealed record AuditChangeResponse(string Field, string? OldValue, string? NewValue);
