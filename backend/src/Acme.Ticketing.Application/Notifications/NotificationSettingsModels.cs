namespace Acme.Ticketing.Application.Notifications;

/// <summary>Input for <see cref="INotificationSettingsService.UpdateAsync"/>: a full replace guarded by the version the caller last saw (0 when none is stored).</summary>
public sealed record UpdateNotificationSettingsCommand(
    bool Enabled,
    string Language,
    string? SenderName,
    string? ReplyTo,
    string? SmsSenderId,
    bool AttendeeEmail,
    bool AttendeeSms,
    long Version);

/// <summary>Which channels the attendee's confirmation uses.</summary>
public sealed record AttendeeConfirmationsResponse(bool Email, bool Sms);

/// <summary>The organizer's notification settings as the API returns them (<c>version</c> 0 means defaults, nothing stored).</summary>
public sealed record NotificationSettingsResponse(
    bool Enabled,
    string Language,
    string? SenderName,
    string? ReplyTo,
    string? SmsSenderId,
    AttendeeConfirmationsResponse AttendeeConfirmations,
    long Version);
