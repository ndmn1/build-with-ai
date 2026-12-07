using Acme.Ticketing.Application.Caching;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Infrastructure.Resilience;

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
public sealed class CircuitBreaker
{
    private readonly Func<(int FailuresBeforeOpen, int OpenSeconds)> _settings;
    private readonly TimeProvider _clock;
    private readonly Lock _gate = new();
    private CircuitState _state = CircuitState.Closed;
    private int _failures;
    private DateTimeOffset _openedAt;
    private bool _probing;

    /// <summary>The breaker of the read cache: thresholds come from <c>Cache:Breaker</c>.</summary>
    public CircuitBreaker(IOptions<CacheOptions> options, TimeProvider clock)
        : this(() => (options.Value.Breaker.FailuresBeforeOpen, options.Value.Breaker.OpenSeconds), clock)
    {
    }

    /// <summary>A breaker with its own thresholds, read on each call (messaging and notification channels, feature 012).</summary>
    public CircuitBreaker(Func<(int FailuresBeforeOpen, int OpenSeconds)> settings, TimeProvider clock)
    {
        _settings = settings;
        _clock = clock;
    }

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

    /// <summary>
    /// True while calls are refused: the circuit is open and its open period has not passed, or its one probe is in flight. Unlike
    /// <see cref="TryAcquire"/> it never takes the probe, so it may be read as often as needed (notification channels, feature 012).
    /// </summary>
    public bool IsRefusing
    {
        get
        {
            lock (_gate)
            {
                return _state switch
                {
                    CircuitState.Open => _clock.GetUtcNow() - _openedAt < TimeSpan.FromSeconds(_settings().OpenSeconds),
                    CircuitState.HalfOpen => _probing,
                    _ => false,
                };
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
                case CircuitState.Open when _clock.GetUtcNow() - _openedAt >= TimeSpan.FromSeconds(_settings().OpenSeconds):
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
            if (_state == CircuitState.HalfOpen || (_state == CircuitState.Closed && _failures >= _settings().FailuresBeforeOpen))
            {
                _state = CircuitState.Open;
                _openedAt = _clock.GetUtcNow();
                return true;
            }

            return false;
        }
    }
}
