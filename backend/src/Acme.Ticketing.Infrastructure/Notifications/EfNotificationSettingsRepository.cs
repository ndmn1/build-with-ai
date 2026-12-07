using Acme.Ticketing.Application.Notifications;
using Acme.Ticketing.Domain.Notifications;
using Acme.Ticketing.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Acme.Ticketing.Infrastructure.Notifications;

/// <summary>
/// The current organizer's notification settings (feature 012 data-model.md <c>notification_settings</c>), through the tenant filter.
/// <see cref="GetAsync"/> is the reader the consumer and dispatcher use (defaults when nothing is stored); <see cref="GetForChangeAsync"/>
/// and <see cref="Add"/> are the tracked access the settings endpoints of the organizer API reuse.
/// </summary>
public sealed class EfNotificationSettingsRepository(TicketingDbContext dbContext) : INotificationSettingsReader, INotificationSettingsRepository
{
    public async Task<NotificationSettingsView> GetAsync(CancellationToken cancellationToken)
    {
        var row = await dbContext.NotificationSettings.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        return row is null
            ? NotificationSettingsView.Defaults
            : new NotificationSettingsView(row.Enabled, row.Language, row.SenderName, row.ReplyTo, row.SmsSenderId, row.AttendeeEmail, row.AttendeeSms);
    }

    /// <summary>The stored settings entity, tracked, or <see langword="null"/> when the organizer never saved any.</summary>
    public Task<NotificationSettings?> GetForChangeAsync(CancellationToken cancellationToken) =>
        dbContext.NotificationSettings.FirstOrDefaultAsync(cancellationToken);

    public void Add(NotificationSettings settings) => dbContext.NotificationSettings.Add(settings);

    public void Update(NotificationSettings settings) => dbContext.NotificationSettings.Update(settings);

    public void SetOriginalVersion(NotificationSettings settings, long version) =>
        dbContext.Entry(settings).Property(s => s.Version).OriginalValue = version;
}
