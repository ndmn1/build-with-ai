using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Acme.Ticketing.Api.Live;

/// <summary>One log line per key per interval, with the number of lines left out since (the repeating warnings of the hub and the sender).</summary>
public sealed class LiveLogLimiter(TimeProvider clock)
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<string, State> _states = new();

    /// <summary>True when the caller should log now; <paramref name="suppressed"/> is how many were left out before.</summary>
    public bool TryPass(string key, out int suppressed)
    {
        var state = _states.GetOrAdd(key, static _ => new State());
        lock (state)
        {
            var now = clock.GetUtcNow();
            if (state.LastLogged is { } last && now - last < Interval)
            {
                state.Suppressed++;
                suppressed = 0;
                return false;
            }

            state.LastLogged = now;
            suppressed = state.Suppressed;
            state.Suppressed = 0;
            return true;
        }
    }

    private sealed class State
    {
        public DateTimeOffset? LastLogged { get; set; }

        public int Suppressed { get; set; }
    }
}

/// <summary>
/// Source-generated log messages of the hub and the sender (contracts/telemetry.md, OBS-01). No message takes a tenant, a user, a connection,
/// a payload or the backplane connection string. Repeating warnings are rate limited by <see cref="LiveLogLimiter"/>.
/// </summary>
internal static partial class LiveHubLog
{
    [LoggerMessage(EventId = 6052, Level = LogLevel.Warning, Message = "Live update dropped {Kind} {Reason}; resync follows, {Suppressed} similar not logged")]
    public static partial void UpdateDropped(ILogger logger, string kind, string reason, int suppressed);

    [LoggerMessage(EventId = 6053, Level = LogLevel.Warning, Message = "Live backplane unreachable; updates are dropped and a resync follows when it returns, {Suppressed} similar not logged")]
    public static partial void BackplaneUnreachable(ILogger logger, int suppressed);

    [LoggerMessage(EventId = 6054, Level = LogLevel.Warning, Message = "Live connection refused {Reason}, {Suppressed} similar not logged")]
    public static partial void ConnectionRefused(ILogger logger, string reason, int suppressed);

    [LoggerMessage(EventId = 6055, Level = LogLevel.Warning, Message = "A stalled live subscriber was dropped after {TimeoutMilliseconds} ms, {Suppressed} similar not logged")]
    public static partial void SubscriberDropped(ILogger logger, int timeoutMilliseconds, int suppressed);
}
