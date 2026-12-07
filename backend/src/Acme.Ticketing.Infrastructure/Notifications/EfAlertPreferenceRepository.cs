using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Notifications;
using Acme.Ticketing.Domain.Notifications;
using Acme.Ticketing.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Acme.Ticketing.Infrastructure.Notifications;

/// <summary>
/// The current organizer's alert preferences (data-model.md <c>alert_preferences</c>, <c>alert_subscriptions</c>), through the tenant
/// filter. The reader members return the addresses to the consumer and dispatcher only; <see cref="GetForChangeAsync"/>, <see cref="Add"/>
/// and <see cref="Remove"/> are the tracked access the organizer API reuses.
/// </summary>
public sealed class EfAlertPreferenceRepository(TicketingDbContext dbContext) : IAlertPreferenceReader, IAlertPreferenceRepository
{
    public async Task<IReadOnlyList<AlertRecipient>> ListAsync(CancellationToken cancellationToken)
    {
        var rows = await dbContext.AlertPreferences.AsNoTracking().OrderBy(p => p.UserId).ToListAsync(cancellationToken);
        return [.. rows.Select(ToRecipient)];
    }

    public async Task<AlertRecipient?> GetAsync(string userId, CancellationToken cancellationToken)
    {
        var row = await dbContext.AlertPreferences.AsNoTracking().FirstOrDefaultAsync(p => p.UserId == userId, cancellationToken);
        return row is null ? null : ToRecipient(row);
    }

    public Task<AlertPreference?> GetForChangeAsync(string userId, CancellationToken cancellationToken) =>
        dbContext.AlertPreferences.FirstOrDefaultAsync(p => p.UserId == userId, cancellationToken);

    public void Add(AlertPreference preference) => dbContext.AlertPreferences.Add(preference);

    public void Remove(AlertPreference preference) => dbContext.AlertPreferences.Remove(preference);

    /// <summary>
    /// Marks only the preference row itself as changed (never its subscriptions, which the change tracker follows on its own), so a save
    /// that changed nothing but the subscriptions still writes a new version.
    /// </summary>
    public void Update(AlertPreference preference)
    {
        var entry = dbContext.Entry(preference);
        if (entry.State == EntityState.Unchanged)
        {
            entry.State = EntityState.Modified;
        }
    }

    public void SetOriginalVersion(AlertPreference preference, long version) =>
        dbContext.Entry(preference).Property(p => p.Version).OriginalValue = version;

    public async Task<PagedResult<AlertPreference>> ListAsync(PageRequest page, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(page);
        var query = dbContext.AlertPreferences.AsNoTracking();
        var total = await query.CountAsync(cancellationToken);
        List<AlertPreference> items = page.SkipWithin(total) is { } skip
            ? await query.OrderBy(p => p.UserId).ThenBy(p => p.Id).Skip(skip).Take(page.PageSize).ToListAsync(cancellationToken)
            : [];
        return new PagedResult<AlertPreference>(items, page.Page, page.PageSize, total);
    }

    private static AlertRecipient ToRecipient(AlertPreference row) => new(
        row.UserId,
        row.Email,
        row.Phone,
        [.. row.Subscriptions.Select(s => new AlertSubscriptionView(s.Kind, s.Channel, s.ChangeKindList))]);
}
