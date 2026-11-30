namespace Acme.Ticketing.Domain.Audit;

/// <summary>
/// One changed field of an update: the camelCase API field name and its old and new values in the API's
/// text form (timestamps <c>yyyy-MM-ddTHH:mm:ss.ffffffZ</c>, invariant numbers, <see langword="null"/> for
/// no value). Data-model.md <c>AuditChange.Field</c>, <c>OldValue</c>, <c>NewValue</c>.
/// </summary>
public sealed record AuditChange(string Field, string? OldValue, string? NewValue);
