using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Application.Notifications;

/// <summary>
/// The per-organizer daily cap (research R127, FR-1222): one atomic conditional increment per planned message, UTC day. Runs in the
/// consumer's transaction, so a failed plan does not use up the day. Skipped rows and retries are never counted.
/// </summary>
public sealed class DailyCapGate(INotificationStore store, IOptions<NotificationOptions> options, TimeProvider clock)
{
    /// <summary>False when the organizer has reached <see cref="NotificationOptions.DailyCapPerOrganizer"/> today; nothing is counted then.</summary>
    public Task<bool> TryAdmitAsync(CancellationToken cancellationToken) =>
        store.TryIncrementDailyCountAsync(DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime), options.Value.DailyCapPerOrganizer, cancellationToken);
}
