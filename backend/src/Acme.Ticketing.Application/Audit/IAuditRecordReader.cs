using Acme.Ticketing.Domain.Audit;

namespace Acme.Ticketing.Application.Audit;

/// <summary>
/// Read-only access to the current organizer's audit records. There is deliberately no write member: records
/// are added only by the audit trail, inside the save of the change they describe (FR-116, research R30).
/// </summary>
public interface IAuditRecordReader
{
    /// <summary>One filtered page, newest first (ties: newest ID first), plus the total number of matches.</summary>
    Task<(IReadOnlyList<AuditRecord> Items, int TotalCount)> SearchAsync(ListAuditRecordsQuery query, CancellationToken cancellationToken);
}
