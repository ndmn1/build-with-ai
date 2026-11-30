using Acme.Ticketing.Api.Contracts.AuditRecords;
using Acme.Ticketing.Application.Audit;
using Riok.Mapperly.Abstractions;

namespace Acme.Ticketing.Api.Mapping;

/// <summary>Request DTO → query mapping (API-08). Runs after validation.</summary>
[Mapper(ThrowOnMappingNullMismatch = true)]
public static partial class AuditRecordsApiMapper
{
    public static partial ListAuditRecordsQuery ToQuery(this ListAuditRecordsRequest request);
}
