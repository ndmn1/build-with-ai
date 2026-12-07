namespace Acme.Ticketing.Application.Caching;

/// <summary>The writes that change what a cached read shows (the rows of the invalidation table).</summary>
public enum CacheWrite
{
    VenueCreate,
    VenueUpdate,
    VenueDelete,
    EventCreate,
    EventUpdate,
    EventDelete,
    TicketTypeCreate,
    TicketTypeUpdate,
    TicketTypeDelete,
}

/// <summary>
/// Replaces the scope tokens a write can change (research R99). <see cref="ScopesFor"/> is the single invalidation table of
/// contracts/cache-port.md. <see cref="InvalidateAsync(IReadOnlyCollection{CacheScope})"/> never throws and has no caller token:
/// a cancelled request must not leave stale answers, and the cache port bounds its own waiting.
/// </summary>
public sealed class CacheInvalidator(IReadCache cache, CacheTelemetry telemetry)
{
    /// <summary>The longest the database fallback (raising the epoch) may take once the cache itself has failed.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

    /// <summary>The scopes <paramref name="write"/> replaces. <paramref name="eventId"/> is needed for event delete and every ticket type write.</summary>
    public static IReadOnlyList<CacheScope> ScopesFor(CacheWrite write, Guid tenantId, Guid? eventId = null)
    {
        CacheScope TicketTypes() => CacheKeys.TicketTypesScope(
            tenantId,
            eventId ?? throw new ArgumentException("The event ID is required for this write.", nameof(eventId)));

        return write switch
        {
            CacheWrite.VenueCreate => [CacheKeys.VenuesScope(tenantId)],
            CacheWrite.VenueUpdate or CacheWrite.VenueDelete => [CacheKeys.VenuesScope(tenantId), CacheKeys.EventsScope(tenantId)],
            CacheWrite.EventCreate or CacheWrite.EventUpdate => [CacheKeys.EventsScope(tenantId)],
            CacheWrite.EventDelete => [CacheKeys.EventsScope(tenantId), TicketTypes()],
            CacheWrite.TicketTypeCreate or CacheWrite.TicketTypeUpdate or CacheWrite.TicketTypeDelete => [TicketTypes()],
            _ => throw new ArgumentOutOfRangeException(nameof(write)),
        };
    }

    /// <summary>What the seeder replaces for a tenant: venues, events and the ticket types of each seeded event.</summary>
    public static IReadOnlyList<CacheScope> ScopesForSeeder(Guid tenantId, IEnumerable<Guid> eventIds)
    {
        ArgumentNullException.ThrowIfNull(eventIds);
        return [CacheKeys.VenuesScope(tenantId), CacheKeys.EventsScope(tenantId), .. eventIds.Select(id => CacheKeys.TicketTypesScope(tenantId, id))];
    }

    public Task<InvalidationResult> InvalidateAsync(CacheWrite write, Guid tenantId, Guid? eventId = null) =>
        InvalidateAsync(ScopesFor(write, tenantId, eventId));

    public async Task<InvalidationResult> InvalidateAsync(IReadOnlyCollection<CacheScope> scopes)
    {
        ArgumentNullException.ThrowIfNull(scopes);

        InvalidationResult result;
        using (var own = new CancellationTokenSource(Limit))
        {
            try
            {
                result = await cache.InvalidateAsync(scopes, own.Token);
            }
            catch (Exception)
            {
                result = InvalidationResult.Failed;
            }
        }

        foreach (var kind in scopes.Select(KindOf).Distinct())
        {
            telemetry.RecordInvalidation(kind, result);
        }

        return result;
    }

    private static CacheKind KindOf(CacheScope scope) => scope.Module switch
    {
        CacheKeys.VenuesModule => CacheKind.Venue,
        CacheKeys.TicketTypesModule => CacheKind.TicketType,
        _ => CacheKind.Event,
    };
}
