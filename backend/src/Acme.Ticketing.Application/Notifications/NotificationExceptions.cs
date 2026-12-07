namespace Acme.Ticketing.Application.Notifications;

/// <summary>
/// A retry was asked for a message that is not <c>failed</c> (contracts/notifications-api.md): a sent, skipped, queued or retrying message
/// cannot be sent again this way. Maps to 409 with the problem type <c>notification-not-retryable</c>. The message is client-safe.
/// </summary>
public sealed class NotificationNotRetryableException : Exception
{
    public NotificationNotRetryableException()
        : this("Only a failed message can be retried.")
    {
    }

    public NotificationNotRetryableException(string message)
        : base(message)
    {
    }

    public NotificationNotRetryableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>The status the message had when the retry was refused.</summary>
    public string? Status { get; init; }
}

/// <summary>
/// A test message was asked for while notifications are off for the organizer (or for the whole service). Maps to 422 with the problem type
/// <c>notifications-off</c>. The message is client-safe.
/// </summary>
public sealed class NotificationsOffException : Exception
{
    public NotificationsOffException()
        : this("Notifications are off for this organizer. Turn them on in the notification settings first.")
    {
    }

    public NotificationsOffException(string message)
        : base(message)
    {
    }

    public NotificationsOffException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
