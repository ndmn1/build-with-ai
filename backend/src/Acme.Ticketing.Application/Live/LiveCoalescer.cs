using System.Collections.Concurrent;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Application.Live;

/// <summary>
/// Keeps the newest update per <c>(tenant, kind, event, ticket type)</c> for <c>1000 / MaxUpdatesPerSecondPerSubscriber</c> ms, then
/// sends it, so a sale-day burst becomes a bounded stream and a screen sees the latest figures, not every step (research R130). Memory is
/// bounded: past <see cref="MaxPending"/> keys an update is sent at once. A send that does not succeed is a dropped update; the organizer is
/// then owed one <c>resync</c>, retried every second until it is sent (FR-1227). Sending never blocks the caller: the consumer returns as
/// soon as the update is queued.
/// </summary>
public sealed class LiveCoalescer : IDisposable
{
    public const int MaxPending = 10_000;

    private static readonly TimeSpan ResyncRetry = TimeSpan.FromSeconds(1);

    private readonly Dictionary<Key, LiveUpdate> _pending = [];
    private readonly Dictionary<Key, ITimer> _timers = [];
    private readonly object _pendingLock = new();
    private readonly ConcurrentDictionary<Guid, byte> _resyncOwed = new();
    private readonly ILiveSender _sender;
    private readonly LiveTelemetry _telemetry;
    private readonly LiveState _state;
    private readonly TimeProvider _clock;
    private readonly IOptions<LiveOptions> _options;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _resyncLock = new();
    private ITimer? _resyncTimer;
    private bool _disposed;

    public LiveCoalescer(ILiveSender sender, LiveTelemetry telemetry, LiveState state, IOptions<LiveOptions> options, TimeProvider clock)
    {
        _sender = sender;
        _telemetry = telemetry;
        _state = state;
        _options = options;
        _clock = clock;
    }

    /// <summary>Updates waiting for their window (for tests and gauges).</summary>
    public int PendingCount
    {
        get
        {
            lock (_pendingLock)
            {
                return _pending.Count;
            }
        }
    }

    /// <summary>Organizers that are owed a <c>resync</c> (for tests).</summary>
    public int ResyncOwedCount => _resyncOwed.Count;

    private TimeSpan Window => TimeSpan.FromMilliseconds(1000.0 / Math.Max(1, _options.Value.MaxUpdatesPerSecondPerSubscriber));

    public void Submit(LiveUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);
        if (_disposed)
        {
            return;
        }

        var key = new Key(update.TenantId, update.Kind, update.EventId, update.TicketTypeId);
        lock (_pendingLock)
        {
            if (_pending.Count >= MaxPending && !_pending.ContainsKey(key))
            {
                _ = SendAsync(update);
                return;
            }

            if (_pending.ContainsKey(key))
            {
                _pending[key] = update;
                _telemetry.RecordCoalesced(update.Kind);
                return;
            }

            _pending[key] = update;
            _timers[key] = _clock.CreateTimer(_ => Flush(key), null, Window, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Records that updates of <paramref name="tenantId"/> were not delivered, so a <c>resync</c> follows once sending works.</summary>
    public void OweResync(Guid tenantId)
    {
        _resyncOwed[tenantId] = 0;
        lock (_resyncLock)
        {
            _resyncTimer ??= _clock.CreateTimer(_ => _ = RetryResyncAsync(), null, ResyncRetry, ResyncRetry);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _stop.Cancel();
        lock (_pendingLock)
        {
            foreach (var timer in _timers.Values)
            {
                timer.Dispose();
            }

            _timers.Clear();
            _pending.Clear();
        }

        lock (_resyncLock)
        {
            _resyncTimer?.Dispose();
            _resyncTimer = null;
        }

        _stop.Dispose();
    }

    private void Flush(Key key)
    {
        LiveUpdate? update;
        lock (_pendingLock)
        {
            if (_timers.Remove(key, out var timer))
            {
                timer.Dispose();
            }

            _pending.Remove(key, out update);
        }

        if (update is not null)
        {
            _ = SendAsync(update);
        }
    }

    private async Task SendAsync(LiveUpdate update)
    {
        try
        {
            var result = await _sender.SendAsync(update, _stop.Token);
            if (result == LiveSendResult.Sent)
            {
                _telemetry.RecordSent(update.Kind);
                _state.BackplaneFailing = false;
                return;
            }

            _telemetry.RecordDropped(result == LiveSendResult.Backplane ? "backplane" : "timeout");
            if (result == LiveSendResult.Backplane)
            {
                _state.BackplaneFailing = true;
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            return;
        }
#pragma warning disable CA1031 // A failing send is a dropped update and never an unobserved task exception.
        catch (Exception)
#pragma warning restore CA1031
        {
            _telemetry.RecordDropped("timeout");
        }

        OweResync(update.TenantId);
    }

    private async Task RetryResyncAsync()
    {
        foreach (var tenantId in _resyncOwed.Keys)
        {
            try
            {
                var result = await _sender.SendResyncAsync(tenantId, _clock.GetUtcNow(), _stop.Token);
                if (result == LiveSendResult.Sent)
                {
                    _resyncOwed.TryRemove(tenantId, out _);
                    _state.BackplaneFailing = false;
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // Retried at the next tick.
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }

        if (_resyncOwed.IsEmpty)
        {
            lock (_resyncLock)
            {
                if (_resyncOwed.IsEmpty)
                {
                    _resyncTimer?.Dispose();
                    _resyncTimer = null;
                }
            }
        }
    }

    private readonly record struct Key(Guid TenantId, string Kind, Guid EventId, Guid? TicketTypeId);
}
