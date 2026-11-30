using Acme.Ticketing.Domain.Audit;
using Riok.Mapperly.Abstractions;

namespace Acme.Ticketing.Application.Audit;

/// <summary>Entity → response mapping (A03, API-08). The organizer and the persistence stamps are never mapped.</summary>
[Mapper]
public static partial class AuditRecordMapper
{
    [MapperIgnoreSource(nameof(AuditRecord.TenantId))]
    [MapperIgnoreSource(nameof(AuditRecord.Version))]
    [MapperIgnoreSource(nameof(AuditRecord.CreatedAt))]
    [MapperIgnoreSource(nameof(AuditRecord.CreatedBy))]
    [MapperIgnoreSource(nameof(AuditRecord.UpdatedAt))]
    [MapperIgnoreSource(nameof(AuditRecord.UpdatedBy))]
    [MapperIgnoreSource(nameof(AuditRecord.ActorId))]
    [MapperIgnoreSource(nameof(AuditRecord.ActorName))]
    [MapPropertyFromSource(nameof(AuditRecordResponse.Actor), Use = nameof(ToActor))]
    [MapProperty(nameof(AuditRecord.Outcome), nameof(AuditRecordResponse.Outcome), Use = nameof(ToOutcomeText))]
    public static partial AuditRecordResponse ToResponse(this AuditRecord source);

    private static partial AuditChangeResponse ToResponse(AuditChange source);

    private static AuditActorResponse ToActor(AuditRecord source) => new(source.ActorId, source.ActorName);

    /// <summary><c>Succeeded</c> → <c>succeeded</c>, the API's camelCase enum text.</summary>
    private static string ToOutcomeText(AuditOutcome outcome) => outcome switch
    {
        AuditOutcome.Succeeded => "succeeded",
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Unknown audit outcome."),
    };
}
