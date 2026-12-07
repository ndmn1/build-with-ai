using System.Collections.Concurrent;

namespace Acme.Ticketing.Infrastructure.Caching;

/// <summary>
/// One log line per key per interval, with the number of lines left out since the last one (research R103, FR-1117). The
/// interval is a constant, not a setting.
/// </summary>
public sealed class LogRateLimiter(TimeProvider clock)
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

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
