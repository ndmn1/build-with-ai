namespace Acme.Ticketing.Application.Notifications;

/// <summary>The fixed reason list of <c>notification_messages.reason</c> (data-model.md). Provider text is never a reason code.</summary>
public static class ReasonCodes
{
    public const string ChannelOff = "channel-off";

    public const string NotificationsOff = "notifications-off";

    public const string NoContact = "no-contact";

    public const string OrganizerSuspended = "organizer-suspended";

    public const string DataErased = "data-erased";

    public const string DailyCap = "daily-cap";

    public const string InvalidRecipient = "invalid-recipient";

    public const string SenderRefused = "sender-refused";

    public const string ProviderRejected = "provider-rejected";

    public const string ProviderUnavailable = "provider-unavailable";

    public const string Timeout = "timeout";

    public const string AttemptsExhausted = "attempts-exhausted";

    public const string Expired = "expired";

    public static IReadOnlyList<string> All { get; } =
    [
        ChannelOff, NotificationsOff, NoContact, OrganizerSuspended, DataErased, DailyCap, InvalidRecipient, SenderRefused,
        ProviderRejected, ProviderUnavailable, Timeout, AttemptsExhausted, Expired,
    ];

    public static bool IsKnown(string? reason) => reason is not null && All.Contains(reason, StringComparer.Ordinal);
}
