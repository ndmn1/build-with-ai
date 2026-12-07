using System.Diagnostics;
using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Infrastructure.Messaging;

/// <summary>
/// Moves recorded events from the outbox to the transport (research R114, FR-1203, INT-01, OBS-06). It runs on every copy of the service, only
/// while <c>Messaging:Enabled</c> and <c>Messaging:WorkersEnabled</c>, and wakes every <c>Outbox:PollIntervalMilliseconds</c>. Each cycle takes
/// pending replay requests first, then claims unpublished rows in id order, publishes each with a confirm through <see cref="IMessagePublisher"/>
/// and marks it published. A failed publish releases the row with a reason code, counts the failure, feeds the circuit breaker and backs off
/// (1 s doubling, never longer than the breaker's open time); while the breaker is open nothing is claimed, and a probe closes it. A crash
/// between publish and mark republishes after the claim lapses: delivery is at least once, consumers cope (research R117). It samples the outbox
/// gauges each cycle and stops cleanly, handing unattempted claims back.
/// </summary>
public sealed class OutboxRelayService(
    IServiceScopeFactory scopes,
    IServiceProvider services,
    IOptions<MessagingOptions> options,
    MessagingState state,
    MessagingTelemetry telemetry,
    TimeProvider clock,
    IHostApplicationLifetime lifetime,
    ILogger<OutboxRelayService> logger) : BackgroundService
{
    /// <summary>The span source shared with the consumer runner (<c>messaging.relay.publish</c> and <c>messaging.consume</c>).</summary>
    public const string ActivitySourceName = ConsumerRunner.ActivitySourceName;

    private static readonly ActivitySource Source = new(ActivitySourceName);

    private static readonly TimeSpan ReleaseTimeout = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan DeadCountInterval = TimeSpan.FromSeconds(15);

    private readonly string _holder = BuildHolderId();
    private readonly HashSet<string> _deadReported = [];

    private IMessagePublisher? _publisher;
    private TimeSpan _backoff = TimeSpan.Zero;
    private DateTimeOffset _deadCountedAt = DateTimeOffset.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            return;
        }

        MessagingLog.Enabled(logger, settings.Provider, settings.WorkersEnabled);
        if (!settings.WorkersEnabled)
        {
            MessagingLog.WorkersDisabled(logger);
            return;
        }

        _publisher = services.GetRequiredService<IMessagePublisher>();

        try
        {
            await WaitForApplicationStartedAsync(stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                var wait = await CycleAsync(settings, stoppingToken);
                if (wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, clock, stoppingToken);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down: claims in progress were handed back.
        }
    }

    private async Task WaitForApplicationStartedAsync(CancellationToken stoppingToken)
    {
        if (lifetime.ApplicationStarted.IsCancellationRequested)
        {
            return;
        }

        var started = new TaskCompletionSource();
        await using var registration = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        await started.Task.WaitAsync(stoppingToken);
    }

    /// <summary>One wake-up. Returns how long to sleep before the next one.</summary>
    private async Task<TimeSpan> CycleAsync(MessagingOptions settings, CancellationToken stoppingToken)
    {
        var poll = TimeSpan.FromMilliseconds(settings.Outbox.PollIntervalMilliseconds);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var outbox = scope.ServiceProvider.GetRequiredService<IOutboxStore>();
            var relayStore = scope.ServiceProvider.GetRequiredService<IOutboxRelayStore>();
            var deadEvents = scope.ServiceProvider.GetRequiredService<IDeadEventStore>();

            var more = false;
            var failed = false;
            if (state.Breaker.TryAcquire())
            {
                var batch = state.PublishFailing ? 1 : settings.Outbox.BatchSize;
                var replays = await ClaimReplaysAsync(relayStore, deadEvents, batch, stoppingToken);
                var worked = replays.Worked;
                failed = replays.Failed;
                if (!failed)
                {
                    var published = await PublishClaimedAsync(outbox, relayStore, settings, batch, stoppingToken);
                    worked |= published.Worked;
                    failed = published.Failed;
                    more = published.Full;
                }

                if (!worked && !failed)
                {
                    // Nothing was due, so there was no probe: settle the breaker instead of leaving it half-open.
                    CloseBreaker();
                }
            }

            await SampleAsync(scope.ServiceProvider, outbox, stoppingToken);
            if (failed)
            {
                return NextBackoff(settings);
            }

            _backoff = TimeSpan.Zero;
            return more ? TimeSpan.Zero : poll;
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (state.LogLimiter.TryPass("relay-cycle", out var suppressed))
            {
                MessagingLog.RelayCycleFailed(logger, ex.GetType().Name, suppressed);
            }

            return NextBackoff(settings);
        }
    }

    private static string BuildHolderId()
    {
        var id = $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid():N}";
        return id.Length <= OutboxMessage.ClaimedByMaxLength ? id : id[^OutboxMessage.ClaimedByMaxLength..];
    }

    private TimeSpan NextBackoff(MessagingOptions settings)
    {
        var cap = TimeSpan.FromSeconds(Math.Max(1, Math.Min(30, settings.Outbox.BreakerOpenSeconds)));
        _backoff = _backoff == TimeSpan.Zero ? TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(Math.Min(_backoff.TotalSeconds * 2, cap.TotalSeconds));
        return _backoff > cap ? cap : _backoff;
    }

    private async Task<(bool Worked, bool Failed)> ClaimReplaysAsync(IOutboxRelayStore relayStore, IDeadEventStore deadEvents, int batch, CancellationToken stoppingToken)
    {
        var replays = await deadEvents.ClaimReplaysAsync(Math.Min(batch, 50), stoppingToken);
        foreach (var replay in replays)
        {
            var record = await relayStore.GetAsync(replay.MessageId, stoppingToken);
            if (record is null)
            {
                MessagingLog.ReplayRowMissing(logger, replay.MessageId);
                await deadEvents.MarkReplayedAsync(replay.Id, clock.GetUtcNow(), stoppingToken);
                continue;
            }

            var reason = await TryPublishAsync(record.Envelope, replay.Consumer, stoppingToken);
            if (reason is not null)
            {
                OnFailure(reason);
                return (true, true);
            }

            await deadEvents.MarkReplayedAsync(replay.Id, clock.GetUtcNow(), stoppingToken);
            OnSuccess(record.Envelope);
            MessagingLog.Replayed(logger, replay.MessageId, replay.Consumer);
        }

        return (replays.Count > 0, false);
    }

    private async Task<(bool Worked, bool Failed, bool Full)> PublishClaimedAsync(
        IOutboxStore outbox, IOutboxRelayStore relayStore, MessagingOptions settings, int batch, CancellationToken stoppingToken)
    {
        var claimed = await outbox.ClaimAsync(batch, clock.GetUtcNow(), _holder, settings.Outbox.ClaimSeconds, stoppingToken);
        if (claimed.Count == 0)
        {
            return (false, false, false);
        }

        for (var i = 0; i < claimed.Count; i++)
        {
            var record = claimed[i];
            var id = record.Envelope.MessageId;
            string? reason;
            try
            {
                reason = await TryPublishAsync(record.Envelope, null, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                await UnclaimAsync(relayStore, claimed.Skip(i).Select(c => c.Envelope.MessageId).ToList());
                throw;
            }

            if (reason is not null)
            {
                OnFailure(reason);
                using var releaseTimeout = new CancellationTokenSource(ReleaseTimeout);
                await outbox.ReleaseAsync(id, reason, releaseTimeout.Token);
                await UnclaimAsync(relayStore, claimed.Skip(i + 1).Select(c => c.Envelope.MessageId).ToList());
                return (true, true, false);
            }

            await outbox.MarkPublishedAsync(id, clock.GetUtcNow(), stoppingToken);
            OnSuccess(record.Envelope);
        }

        return (true, false, claimed.Count >= batch);
    }

    /// <summary>Publishes with the span; returns <see langword="null"/> when confirmed, else the reason code of the failure.</summary>
    private async Task<string?> TryPublishAsync(MessageEnvelope envelope, string? target, CancellationToken stoppingToken)
    {
        using var activity = Source.StartActivity("messaging.relay.publish");
        activity?.SetTag("messaging.type", envelope.Type);
        try
        {
            await _publisher!.PublishAsync(envelope, target, stoppingToken);
            return null;
        }
        catch (MessagePublishException ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error);
            return ex.ReasonTag;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            activity?.SetStatus(ActivityStatusCode.Error);
            return "connection";
        }
    }

    private void OnSuccess(MessageEnvelope envelope)
    {
        telemetry.RecordPublished(envelope.Type);
        CloseBreaker();
        MessagingLog.Published(logger, envelope.Type, envelope.MessageId);
    }

    private void CloseBreaker()
    {
        state.PublishFailing = false;
        if (state.Breaker.RecordSuccess())
        {
            MessagingLog.CircuitClosed(logger);
        }
    }

    private void OnFailure(string reason)
    {
        telemetry.RecordPublishFailure(reason);
        state.PublishFailing = true;
        var settings = options.Value.Outbox;
        if (state.Breaker.RecordFailure())
        {
            MessagingLog.CircuitOpened(logger, settings.BreakerFailures, settings.BreakerOpenSeconds);
        }

        if (state.LogLimiter.TryPass("publish-failed", out var suppressed))
        {
            MessagingLog.PublishFailed(logger, reason, state.LastPending, suppressed);
        }
    }

    private static async Task UnclaimAsync(IOutboxRelayStore relayStore, List<Guid> ids)
    {
        if (ids.Count == 0)
        {
            return;
        }

        using var timeout = new CancellationTokenSource(ReleaseTimeout);
        try
        {
            await relayStore.UnclaimAsync(ids, timeout.Token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The claims lapse on their own at claimed_until.
        }
        catch (OperationCanceledException)
        {
            // Same: the claims lapse on their own.
        }
    }

    private async Task SampleAsync(IServiceProvider provider, IOutboxStore outbox, CancellationToken stoppingToken)
    {
        var stats = await outbox.PendingStatsAsync(stoppingToken);
        state.LastPending = stats.Pending;
        telemetry.SetOutboxStats(stats.Pending, stats.OldestAge);

        var now = clock.GetUtcNow();
        if (now - _deadCountedAt < DeadCountInterval)
        {
            return;
        }

        _deadCountedAt = now;
        var db = provider.GetRequiredService<TicketingDbContext>();
        var counts = await db.DeadEvents
            .IgnoreQueryFilters([TicketingDbContext.TenantFilter])
            .GroupBy(d => d.Consumer)
            .Select(g => new { Consumer = g.Key, Count = g.Count() })
            .ToListAsync(stoppingToken);
        foreach (var count in counts)
        {
            telemetry.SetDeadCount(count.Consumer, count.Count);
            _deadReported.Add(count.Consumer);
        }

        foreach (var consumer in _deadReported.Where(c => counts.All(x => x.Consumer != c)))
        {
            telemetry.SetDeadCount(consumer, 0);
        }
    }
}
