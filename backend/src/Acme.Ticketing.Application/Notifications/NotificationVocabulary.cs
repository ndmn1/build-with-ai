namespace Acme.Ticketing.Application.Notifications;

/// <summary>The statuses of <c>notification_messages.status</c> (data-model.md).</summary>
public static class NotificationStatus
{
    public const string Queued = "queued";

    public const string Retrying = "retrying";

    public const string Sent = "sent";

    public const string Failed = "failed";

    public const string Skipped = "skipped";

    public static bool IsDue(string status) => status is Queued or Retrying;
}

/// <summary>The <c>kind</c> of a message: the attendee confirmation, one alert per alert kind, or a test.</summary>
public static class NotificationKinds
{
    /// <summary>The attendee's confirmation of a paid order.</summary>
    public const string OrderPaid = "order-paid";

    public const string AlertPrefix = "alert-";

    public const string Test = "test";

    public static string Alert(string alertKind) => AlertPrefix + alertKind;

    /// <summary>Every kind a template exists for.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        OrderPaid, Alert("order-paid"), Alert("order-cancelled"), Alert("order-refunded"), Alert("order-expired"), Alert("event-changed"), Alert("sold-out"), Test,
    ];
}

/// <summary>The <c>recipient_kind</c> of a message.</summary>
public static class RecipientKinds
{
    public const string Attendee = "attendee";

    public const string User = "user";

    public const string Address = "address";
}

/// <summary>The status rules of data-model.md "Allowed status changes of a notification message".</summary>
public static class NotificationTransitions
{
    /// <summary>An administrator retry is legal only from <c>failed</c> (a sent or skipped message is terminal).</summary>
    public static bool CanRetry(string status) => status == NotificationStatus.Failed;

    /// <summary>The state a retried message gets: queued, attempts reset, due now (the store also extends <c>expires_at</c>).</summary>
    public static NotificationUpdate Retry(DateTimeOffset now) => new(NotificationStatus.Queued, 0, now, null, null);

    /// <summary>The dedupe key of data-model.md <c>notification_messages.dedupe_key</c>.</summary>
    public static string DedupeKey(string kind, string recipientKind, string recipientRef, string channel, Guid? ticketTypeId = null) =>
        $"{kind}:{recipientKind}:{recipientRef}:{channel}" + (ticketTypeId is { } id ? $":{id}" : string.Empty);
}
