using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Infrastructure.Caching;
using Acme.Ticketing.Infrastructure.Resilience;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Infrastructure.Messaging;

/// <summary>
/// What the relay knows about the transport, shared with the health check and the log: the circuit breaker (thresholds from
/// <c>Messaging:Outbox:BreakerFailures</c> and <c>BreakerOpenSeconds</c>), whether the last publish failed, and the rate limiter of the
/// repeating warnings. A transport that can tell its connection is down may set <see cref="TransportUnavailable"/>.
/// </summary>
public sealed class MessagingState
{
    private volatile bool _publishFailing;
    private volatile bool _transportUnavailable;
    private int _pending;

    public MessagingState(IOptions<MessagingOptions> options, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(options);
        Breaker = new CircuitBreaker(() => (options.Value.Outbox.BreakerFailures, options.Value.Outbox.BreakerOpenSeconds), clock);
        LogLimiter = new LogRateLimiter(clock);
    }

    public CircuitBreaker Breaker { get; }

    public LogRateLimiter LogLimiter { get; }

    /// <summary>True from a failed publish until the next confirmed one.</summary>
    public bool PublishFailing
    {
        get => _publishFailing;
        set => _publishFailing = value;
    }

    /// <summary>Set by a transport whose connection is known to be down; read by the health check.</summary>
    public bool TransportUnavailable
    {
        get => _transportUnavailable;
        set => _transportUnavailable = value;
    }

    /// <summary>The unpublished rows the relay saw last (for the log line of a failure).</summary>
    public int LastPending
    {
        get => Volatile.Read(ref _pending);
        set => Volatile.Write(ref _pending, value);
    }
}
