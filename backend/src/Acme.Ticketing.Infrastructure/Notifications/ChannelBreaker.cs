using System.Collections.Concurrent;
using Acme.Ticketing.Application.Notifications;
using Acme.Ticketing.Infrastructure.Caching;
using Acme.Ticketing.Infrastructure.Resilience;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Infrastructure.Notifications;

/// <summary>
/// One <see cref="CircuitBreaker"/> per channel with the thresholds <c>Notifications:BreakerFailures</c> and <c>BreakerOpenSeconds</c>
/// (research R123), behind <see cref="IChannelBreaker"/>. Reading <see cref="State"/> never takes the probe. It also remembers which
/// channels failed on their last call, for the readiness check.
/// </summary>
public sealed class ChannelBreaker(IOptions<NotificationOptions> options, TimeProvider clock, ILogger<ChannelBreaker> logger) : IChannelBreaker
{
    private readonly ConcurrentDictionary<string, CircuitBreaker> _breakers = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, bool> _failing = new(StringComparer.Ordinal);
    private readonly LogRateLimiter _limiter = new(clock);

    /// <summary>True when the channel's last provider call failed or its breaker is not closed.</summary>
    public bool IsDegraded(string channel) => _failing.GetValueOrDefault(channel) || State(channel) != ChannelBreakerState.Closed;

    public ChannelBreakerState State(string channel)
    {
        var breaker = For(channel);
        if (breaker.State == CircuitState.Closed)
        {
            return ChannelBreakerState.Closed;
        }

        return breaker.IsRefusing ? ChannelBreakerState.Open : ChannelBreakerState.HalfOpen;
    }

    public bool TryAcquire(string channel) => For(channel).TryAcquire();

    public void RecordSuccess(string channel)
    {
        _failing[channel] = false;
        if (For(channel).RecordSuccess())
        {
            NotificationLog.BreakerClosed(logger, channel);
        }
    }

    public void RecordFailure(string channel)
    {
        _failing[channel] = true;
        if (For(channel).RecordFailure() && _limiter.TryPass("breaker-" + channel, out _))
        {
            var settings = options.Value;
            NotificationLog.BreakerOpened(logger, channel, settings.BreakerFailures, settings.BreakerOpenSeconds);
        }
    }

    private CircuitBreaker For(string channel) =>
        _breakers.GetOrAdd(channel, _ => new CircuitBreaker(() => (options.Value.BreakerFailures, options.Value.BreakerOpenSeconds), clock));
}
