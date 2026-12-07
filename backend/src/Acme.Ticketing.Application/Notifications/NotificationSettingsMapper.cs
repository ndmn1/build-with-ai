using Acme.Ticketing.Domain.Notifications;
using Riok.Mapperly.Abstractions;

namespace Acme.Ticketing.Application.Notifications;

/// <summary>Entity → response mapping (A03, API-08). Commands become entities through <c>NotificationSettings.Create</c> and <c>Update</c>.</summary>
[Mapper]
public static partial class NotificationSettingsMapper
{
    [MapPropertyFromSource(nameof(NotificationSettingsResponse.AttendeeConfirmations), Use = nameof(Confirmations))]
    [MapperIgnoreSource(nameof(NotificationSettings.AttendeeEmail))]
    [MapperIgnoreSource(nameof(NotificationSettings.AttendeeSms))]
    [MapperIgnoreSource(nameof(NotificationSettings.TenantId))]
    [MapperIgnoreSource(nameof(NotificationSettings.Id))]
    [MapperIgnoreSource(nameof(NotificationSettings.CreatedAt))]
    [MapperIgnoreSource(nameof(NotificationSettings.CreatedBy))]
    [MapperIgnoreSource(nameof(NotificationSettings.UpdatedAt))]
    [MapperIgnoreSource(nameof(NotificationSettings.UpdatedBy))]
    public static partial NotificationSettingsResponse ToResponse(this NotificationSettings source);

    private static AttendeeConfirmationsResponse Confirmations(NotificationSettings source) => new(source.AttendeeEmail, source.AttendeeSms);

    /// <summary>The effective settings when none are stored: version 0.</summary>
    public static NotificationSettingsResponse Defaults() => new(
        NotificationSettings.DefaultEnabled,
        NotificationSettings.DefaultLanguage,
        null,
        null,
        null,
        new AttendeeConfirmationsResponse(NotificationSettings.DefaultAttendeeEmail, NotificationSettings.DefaultAttendeeSms),
        0);
}
