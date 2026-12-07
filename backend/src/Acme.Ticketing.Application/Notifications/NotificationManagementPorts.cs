using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Domain.Notifications;

namespace Acme.Ticketing.Application.Notifications;

/// <summary>Tracked access to the current organizer's notification settings row, for the settings endpoints (feature 012 US4).</summary>
public interface INotificationSettingsRepository
{
    /// <summary>The stored settings, tracked, or <see langword="null"/> when the organizer never saved any.</summary>
    Task<NotificationSettings?> GetForChangeAsync(CancellationToken cancellationToken);

    void Add(NotificationSettings settings);

    /// <summary>Marks the row changed so the save writes a new version, even when only the entity's own audit entry changed.</summary>
    void Update(NotificationSettings settings);

    /// <summary>Sets the version the caller last saw as the concurrency token's original value (research R7).</summary>
    void SetOriginalVersion(NotificationSettings settings, long version);
}

/// <summary>Tracked access to the current organizer's alert preferences, for the alert preference endpoints (feature 012 US4).</summary>
public interface IAlertPreferenceRepository
{
    /// <summary>The user's preference, tracked, or <see langword="null"/> when none exists for the user in this organizer.</summary>
    Task<AlertPreference?> GetForChangeAsync(string userId, CancellationToken cancellationToken);

    /// <summary>One page of preferences sorted by user id, with the total.</summary>
    Task<PagedResult<AlertPreference>> ListAsync(PageRequest page, CancellationToken cancellationToken);

    void Add(AlertPreference preference);

    /// <summary>Marks the row changed so the save writes a new version when only its subscriptions changed.</summary>
    void Update(AlertPreference preference);

    void Remove(AlertPreference preference);

    void SetOriginalVersion(AlertPreference preference, long version);
}
