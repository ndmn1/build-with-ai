using Acme.Ticketing.Infrastructure.Persistence;

namespace Acme.Ticketing.Infrastructure.Messaging;

/// <summary>Table <c>outbox_messages</c> (feature 012 data-model.md). The row id is the message ID. Append-only for business content.</summary>
public sealed class OutboxMessage : ITenantFilteredRecord
{
    public const int TypeMaxLength = 50;

    public const int CorrelationIdMaxLength = 100;

    public const int ClaimedByMaxLength = 100;

    public const int LastErrorMaxLength = 200;

    public const int PayloadMaxBytes = 8192;

    public Guid Id { get; set; }

    public Guid TenantId { get; set; }

    public string Type { get; set; } = string.Empty;

    public int Version { get; set; } = 1;

    public DateTimeOffset OccurredAt { get; set; }

    public string CorrelationId { get; set; } = string.Empty;

    /// <summary>The JSON <c>data</c> of the envelope.</summary>
    public string Payload { get; set; } = string.Empty;

    public DateTimeOffset? PublishedAt { get; set; }

    public string? ClaimedBy { get; set; }

    public DateTimeOffset? ClaimedUntil { get; set; }

    public int Attempts { get; set; }

    public string? LastError { get; set; }
}

/// <summary>Table <c>consumed_messages</c>: which consumer handled which message (primary key consumer + message id).</summary>
public sealed class ConsumedMessage : ITenantFilteredRecord
{
    public const int ConsumerMaxLength = 50;

    public string Consumer { get; set; } = string.Empty;

    public Guid MessageId { get; set; }

    public Guid TenantId { get; set; }

    public DateTimeOffset ProcessedAt { get; set; }
}

/// <summary>Table <c>dead_events</c>: an event a consumer could not handle, set aside for an operator.</summary>
public sealed class DeadEventRow : ITenantFilteredRecord
{
    public const int ReasonMaxLength = 200;

    public Guid Id { get; set; }

    public Guid TenantId { get; set; }

    public string Consumer { get; set; } = string.Empty;

    public Guid MessageId { get; set; }

    public string Type { get; set; } = string.Empty;

    public string Reason { get; set; } = string.Empty;

    public int Attempts { get; set; }

    public DateTimeOffset DeadAt { get; set; }

    public DateTimeOffset? ReplayRequestedAt { get; set; }

    public DateTimeOffset? ReplayedAt { get; set; }
}
