using Acme.Ticketing.Infrastructure.Persistence;

namespace Acme.Ticketing.Infrastructure.Notifications;

/// <summary>Table <c>notification_messages</c> (feature 012 data-model.md): one planned or sent message. Stores masks and references, never the address (except a test message's, cleared when done).</summary>
public sealed class NotificationMessageRow : ITenantFilteredRecord
{
    public const int KindMaxLength = 30;

    public const int ChannelMaxLength = 20;

    public const int RecipientKindMaxLength = 10;

    public const int RecipientRefMaxLength = 100;

    public const int RecipientMaskedMaxLength = 60;

    public const int DedupeKeyMaxLength = 200;

    public const int ToAddressMaxLength = 254;

    public const int StatusMaxLength = 10;

    public const int ClaimedByMaxLength = 100;

    public const int ReasonMaxLength = 200;

    public Guid Id { get; set; }

    public Guid TenantId { get; set; }

    public Guid? EventMessageId { get; set; }

    public string Kind { get; set; } = string.Empty;

    public string Channel { get; set; } = string.Empty;

    public string RecipientKind { get; set; } = string.Empty;

    public string RecipientRef { get; set; } = string.Empty;

    public string RecipientMasked { get; set; } = string.Empty;

    public string DedupeKey { get; set; } = string.Empty;

    public string? ToAddress { get; set; }

    public string Status { get; set; } = string.Empty;

    public int Attempts { get; set; }

    public DateTimeOffset NextAttemptAt { get; set; }

    public string? ClaimedBy { get; set; }

    public DateTimeOffset? ClaimedUntil { get; set; }

    public string? Reason { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public DateTimeOffset? SentAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }
}

/// <summary>Table <c>notification_daily_counts</c>: messages planned per organizer per UTC day (primary key tenant + day).</summary>
public sealed class NotificationDailyCount : ITenantFilteredRecord
{
    public Guid TenantId { get; set; }

    public DateOnly Day { get; set; }

    public int Count { get; set; }
}

/// <summary>Table <c>sold_out_marks</c>: a ticket type already announced as sold out (primary key tenant + ticket type).</summary>
public sealed class SoldOutMark : ITenantFilteredRecord
{
    public Guid TenantId { get; set; }

    public Guid TicketTypeId { get; set; }

    public DateTimeOffset Since { get; set; }
}
