using Acme.Ticketing.Application.Caching;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Infrastructure.Caching;

public enum CircuitState
{
    Closed,
    Open,
    HalfOpen,
}

/// <summary>
/// Consecutive failures → open for a period → one probe → closed or open again (research R103). While open, calls are refused at
/// once, so an unavailable cache costs the waiting limit a few times per period, not once per request. Settings are read on each
/// call; time comes from <see cref="TimeProvider"/>.
/// </summary>
public sealed class CircuitBreaker(IOptions<CacheOptions> options, TimeProvider clock)
{
    private readonly Lock _gate = new();
    private CircuitState _state = CircuitState.Closed;
    private int _failures;
    private DateTimeOffset _openedAt;
    private bool _probing;

    /// <summary>True while calls are refused or only a probe is allowed. Read by the health check; it never calls the cache.</summary>
    public bool IsOpen
    {
        get
        {
            lock (_gate)
            {
                return _state != CircuitState.Closed;
            }
        }
    }

    public CircuitState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    /// <summary>True when the call may go ahead. After the open period, exactly one probe is let through.</summary>
    public bool TryAcquire()
    {
        lock (_gate)
        {
            switch (_state)
            {
                case CircuitState.Closed:
                    return true;
                case CircuitState.Open when clock.GetUtcNow() - _openedAt >= TimeSpan.FromSeconds(options.Value.Breaker.OpenSeconds):
                    _state = CircuitState.HalfOpen;
                    _probing = true;
                    return true;
                case CircuitState.HalfOpen when !_probing:
                    _probing = true;
                    return true;
                default:
                    return false;
            }
        }
    }

    /// <summary>Resets the count. Returns true when this closed an open circuit.</summary>
    public bool RecordSuccess()
    {
        lock (_gate)
        {
            _failures = 0;
            _probing = false;
            if (_state == CircuitState.Closed)
            {
                return false;
            }

            _state = CircuitState.Closed;
            return true;
        }
    }

    /// <summary>Counts a failure. Returns true when this opened (or reopened) the circuit.</summary>
    public bool RecordFailure()
    {
        lock (_gate)
        {
            _failures++;
            _probing = false;
            if (_state == CircuitState.HalfOpen || (_state == CircuitState.Closed && _failures >= options.Value.Breaker.FailuresBeforeOpen))
            {
                _state = CircuitState.Open;
                _openedAt = clock.GetUtcNow();
                return true;
            }

            return false;
        }
    }
}
