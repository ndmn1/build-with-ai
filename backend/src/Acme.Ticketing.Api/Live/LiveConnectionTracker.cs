using Acme.Ticketing.Application.Live;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Api.Live;

/// <summary>
/// The connections of this copy, per user and per organizer (research R132, FR-1228). The limits are per copy, so the organizer cap is the
/// limit times the number of copies. Holds identifiers only, and the means to abort a connection that stalled.
/// </summary>
public sealed class LiveConnectionTracker(IOptions<LiveOptions> options, LiveTelemetry telemetry)
{
    public const string UserLimit = "user-limit";

    public const string OrganizerLimit = "organizer-limit";

    private readonly object _lock = new();
    private readonly Dictionary<string, Entry> _connections = new(StringComparer.Ordinal);
    private readonly Dictionary<(Guid Tenant, string User), int> _perUser = [];
    private readonly Dictionary<Guid, int> _perTenant = [];

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _connections.Count;
            }
        }
    }

    /// <summary>Adds the connection, or says which limit refuses it. Counts <c>live.subscribers</c> or <c>live.subscribers.refused</c>.</summary>
    public bool TryAdd(string connectionId, Guid tenantId, string userId, Action abort, out string? refusal)
    {
        lock (_lock)
        {
            var settings = options.Value;
            var user = (tenantId, userId);
            if (_perUser.GetValueOrDefault(user) >= settings.MaxConnectionsPerUser)
            {
                refusal = UserLimit;
            }
            else if (_perTenant.GetValueOrDefault(tenantId) >= settings.MaxConnectionsPerOrganizer)
            {
                refusal = OrganizerLimit;
            }
            else
            {
                refusal = null;
                _connections[connectionId] = new Entry(tenantId, userId, abort);
                _perUser[user] = _perUser.GetValueOrDefault(user) + 1;
                _perTenant[tenantId] = _perTenant.GetValueOrDefault(tenantId) + 1;
            }
        }

        if (refusal is null)
        {
            telemetry.SubscriberConnected();
            return true;
        }

        telemetry.RecordRefused(refusal);
        return false;
    }

    /// <summary>Forgets the connection; false when it was never accepted.</summary>
    public bool Remove(string connectionId)
    {
        lock (_lock)
        {
            if (!_connections.Remove(connectionId, out var entry))
            {
                return false;
            }

            Decrement(_perUser, (entry.TenantId, entry.UserId));
            Decrement(_perTenant, entry.TenantId);
        }

        telemetry.SubscriberDisconnected();
        return true;
    }

    /// <summary>The connection ids of one organizer on this copy.</summary>
    public IReadOnlyList<string> ConnectionsOf(Guid tenantId)
    {
        lock (_lock)
        {
            return [.. _connections.Where(c => c.Value.TenantId == tenantId).Select(c => c.Key)];
        }
    }

    /// <summary>Aborts the connection (it then leaves through the normal disconnect path).</summary>
    public void Abort(string connectionId)
    {
        Action? abort;
        lock (_lock)
        {
            abort = _connections.TryGetValue(connectionId, out var entry) ? entry.Abort : null;
        }

        abort?.Invoke();
    }

    private static void Decrement<TKey>(Dictionary<TKey, int> counts, TKey key)
        where TKey : notnull
    {
        if (counts.TryGetValue(key, out var count) && count > 1)
        {
            counts[key] = count - 1;
        }
        else
        {
            counts.Remove(key);
        }
    }

    private sealed record Entry(Guid TenantId, string UserId, Action Abort);
}
