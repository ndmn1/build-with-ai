namespace Acme.Ticketing.Application.Audit;

/// <summary>
/// Input for <see cref="IAuditRecordService.ListAsync"/>: one page of the caller's organizer's records, newest
/// first, with optional exact-match filters and a time range (<see cref="OccurredFrom"/> inclusive,
/// <see cref="OccurredTo"/> exclusive). Research R31.
/// </summary>
public sealed record ListAuditRecordsQuery(
    int Page,
    int PageSize,
    string? ItemType,
    Guid? ItemId,
    string? ActorId,
    string? Action,
    DateTimeOffset? OccurredFrom,
    DateTimeOffset? OccurredTo);
