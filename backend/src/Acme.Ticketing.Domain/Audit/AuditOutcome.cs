namespace Acme.Ticketing.Domain.Audit;

/// <summary>
/// How an audited action ended. Only successful changes are recorded in this feature (FR-115); the value is
/// stored as text so later outcomes need no schema change.
/// </summary>
public enum AuditOutcome
{
    Succeeded,
}
