using Acme.Ticketing.Api.Contracts.Notifications;
using Acme.Ticketing.Application.Notifications;
using Acme.Ticketing.Domain.Notifications;
using Riok.Mapperly.Abstractions;

namespace Acme.Ticketing.Api.Mapping;

/// <summary>Request DTO → command/query mapping (API-08). Runs after validation, so required values are present.</summary>
[Mapper(ThrowOnMappingNullMismatch = true)]
public static partial class NotificationsApiMapper
{
    public static partial ListAlertPreferencesQuery ToQuery(this ListAlertPreferencesRequest request);

    public static partial QueueTestMessageCommand ToCommand(this QueueTestMessageRequest request);

    public static UpdateNotificationSettingsCommand ToCommand(this UpdateNotificationSettingsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new UpdateNotificationSettingsCommand(
            request.Enabled!.Value,
            request.Language!,
            request.SenderName,
            request.ReplyTo,
            request.SmsSenderId,
            request.AttendeeConfirmations!.Email!.Value,
            request.AttendeeConfirmations.Sms!.Value,
            request.Version ?? 0);
    }

    public static PutAlertPreferenceCommand ToCommand(this PutAlertPreferenceRequest request, string userId)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new PutAlertPreferenceCommand(
            userId,
            request.Email,
            request.Phone,
            [.. request.Subscriptions!.Select(s => new AlertSubscriptionRequest(s.Kind!.Trim(), s.Channel!.Trim(), s.ChangeKinds))],
            request.Version ?? 0);
    }

    /// <summary>Parses the <c>sort</c> value (<c>-</c> prefix = descending; default newest first) into the allow-listed field.</summary>
    public static NotificationListQuery ToQuery(this ListNotificationMessagesRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var sort = string.IsNullOrEmpty(request.Sort) ? ListNotificationMessagesRequest.DefaultSort : request.Sort;
        var descending = sort.StartsWith('-');
        var field = string.Equals(descending ? sort[1..] : sort, "status", StringComparison.OrdinalIgnoreCase) ? "status" : "createdAt";
        return new NotificationListQuery(
            Blank(request.Status),
            Blank(request.Channel),
            Blank(request.Kind),
            request.CreatedFrom,
            request.CreatedTo,
            field,
            descending,
            request.Page,
            request.PageSize);
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
