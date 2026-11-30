using Acme.Ticketing.Application.Common;

namespace Acme.Ticketing.Application.Audit;

/// <summary>Audit record use cases (FR-127). Listing is read-only and writes no audit record.</summary>
public interface IAuditRecordService
{
    Task<PagedResult<AuditRecordResponse>> ListAsync(ListAuditRecordsQuery query, CancellationToken cancellationToken);
}

public sealed class AuditRecordService(IAuditRecordReader records) : IAuditRecordService
{
    public async Task<PagedResult<AuditRecordResponse>> ListAsync(ListAuditRecordsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var (items, totalCount) = await records.SearchAsync(query, cancellationToken);
        return new PagedResult<AuditRecordResponse>([.. items.Select(r => r.ToResponse())], query.Page, query.PageSize, totalCount);
    }
}
