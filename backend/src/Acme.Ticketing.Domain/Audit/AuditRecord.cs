using Acme.Ticketing.Domain.Common;

namespace Acme.Ticketing.Domain.Audit;

/// <summary>
/// A permanent record of one change: who, what, which item, when, the outcome and the request's
/// correlation ID (SEC-07, FR-114). Append-only: created only through <see cref="Create"/>, with private
/// setters and no method that changes it; the database refuses updates and deletes (FR-116). The tenant
/// and the version and created/updated stamps are written by persistence on insert.
/// </summary>
public sealed class AuditRecord : Entity, ITenantOwned
{
    public const int ActorIdMaxLength = 100;
    public const int ActorNameMaxLength = 200;
    public const int ActionMaxLength = 100;
    public const int ItemTypeMaxLength = 50;
    public const int CorrelationIdMaxLength = 128;

    private AuditRecord()
    {
    }

    public Guid TenantId { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    public string ActorId { get; private set; } = string.Empty;

    public string? ActorName { get; private set; }

    public string Action { get; private set; } = string.Empty;

    public string ItemType { get; private set; } = string.Empty;

    public Guid ItemId { get; private set; }

    public AuditOutcome Outcome { get; private set; }

    public string CorrelationId { get; private set; } = string.Empty;

    public IReadOnlyList<AuditChange> Changes { get; private set; } = [];

    /// <summary>
    /// Creates a record with outcome <see cref="AuditOutcome.Succeeded"/>. The display name is trimmed, cut to
    /// <see cref="ActorNameMaxLength"/> characters and becomes <see langword="null"/> when blank.
    /// </summary>
    public static AuditRecord Create(
        string actorId,
        string? actorName,
        string action,
        string itemType,
        Guid itemId,
        DateTimeOffset occurredAt,
        string correlationId,
        IReadOnlyList<AuditChange> changes)
    {
        Require(actorId, ActorIdMaxLength, Fields.ActorId);
        Require(action, ActionMaxLength, Fields.Action);
        Require(itemType, ItemTypeMaxLength, Fields.ItemType);
        Require(correlationId, CorrelationIdMaxLength, Fields.CorrelationId);

        if (itemId == Guid.Empty)
        {
            throw new DomainValidationException(Fields.ItemId, "Item ID must be a non-empty GUID.");
        }

        if (changes is null)
        {
            throw new DomainValidationException(Fields.Changes, "Changes are required; use an empty list for none.");
        }

        return new AuditRecord
        {
            ActorId = actorId,
            ActorName = NormalizeActorName(actorName),
            Action = action,
            ItemType = itemType,
            ItemId = itemId,
            OccurredAt = UtcMicroseconds(occurredAt),
            Outcome = AuditOutcome.Succeeded,
            CorrelationId = correlationId,
            Changes = [.. changes],
        };
    }

    /// <summary>Trimmed, at most <see cref="ActorNameMaxLength"/> characters, or <see langword="null"/> when blank.</summary>
    public static string? NormalizeActorName(string? actorName)
    {
        var trimmed = actorName?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        return trimmed.Length > ActorNameMaxLength ? trimmed[..ActorNameMaxLength] : trimmed;
    }

    private static void Require(string value, int maxLength, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new DomainValidationException(field, $"{field} is required.");
        }

        if (value.Length > maxLength)
        {
            throw new DomainValidationException(field, $"{field} must be at most {maxLength} characters.");
        }
    }

    /// <summary>camelCase field names, for domain errors.</summary>
    public static class Fields
    {
        public const string ActorId = "actorId";
        public const string Action = "action";
        public const string ItemType = "itemType";
        public const string ItemId = "itemId";
        public const string CorrelationId = "correlationId";
        public const string Changes = "changes";
    }
}
