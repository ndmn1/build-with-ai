using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Application.Notifications;
using Acme.Ticketing.Infrastructure.Caching;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Infrastructure.Notifications;

/// <summary>
/// Runs <see cref="NotificationDispatcher"/> on every copy of the service (research R123, INT-01, OBS-06): it wakes every
/// <c>Notifications:PollIntervalMilliseconds</c>, only while <c>Notifications:Enabled</c> and <c>Messaging:WorkersEnabled</c>, and
/// repeats at once while a pass fills its batch. Copies share the work through the store's <c>FOR UPDATE SKIP LOCKED</c> claim. It does
/// nothing and resolves nothing while off, logs one line on an API-only copy, backs off after a failed pass and stops cleanly.
/// </summary>
public sealed class NotificationDispatchService(
    IServiceProvider services,
    IOptions<NotificationOptions> options,
    IOptions<MessagingOptions> messaging,
    TimeProvider clock,
    IHostApplicationLifetime lifetime,
    ILogger<NotificationDispatchService> logger) : BackgroundService
{
    private readonly string _worker = BuildWorkerId();
    private readonly LogRateLimiter _limiter = new(clock);
    private TimeSpan _backoff = TimeSpan.Zero;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            return;
        }

        NotificationLog.Enabled(logger, settings.Email.Provider, settings.Sms.Provider, messaging.Value.WorkersEnabled);
        if (!messaging.Value.WorkersEnabled)
        {
            NotificationLog.WorkersDisabled(logger);
            return;
        }

        try
        {
            await WaitForApplicationStartedAsync(stoppingToken);
            var dispatcher = services.GetRequiredService<NotificationDispatcher>();
            var poll = TimeSpan.FromMilliseconds(settings.PollIntervalMilliseconds);
            while (!stoppingToken.IsCancellationRequested)
            {
                var wait = await CycleAsync(dispatcher, settings, poll, stoppingToken);
                if (wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, clock, stoppingToken);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down: claims in progress lapse and another copy (or the next start) sends those messages.
        }
    }

    private static string BuildWorkerId()
    {
        var id = $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid():N}";
        return id.Length <= NotificationMessageRow.ClaimedByMaxLength ? id : id[^NotificationMessageRow.ClaimedByMaxLength..];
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
    private async Task<TimeSpan> CycleAsync(NotificationDispatcher dispatcher, NotificationOptions settings, TimeSpan poll, CancellationToken stoppingToken)
    {
        try
        {
            var result = await dispatcher.DispatchOnceAsync(_worker, stoppingToken);
            if (result.Claimed > 0)
            {
                NotificationLog.Pass(logger, result.Claimed, result.Sent, result.Retried, result.Failed, result.Released);
            }

            if (result.Faulted > 0 && _limiter.TryPass("pass-faulted", out var faulted))
            {
                NotificationLog.PassFaulted(logger, result.Faulted, faulted);
            }

            _backoff = TimeSpan.Zero;

            // A full batch means more may be due; rows only released by an open breaker are not due until the breaker's open time passed.
            return result.Claimed >= settings.DispatchBatchSize && result.Released < result.Claimed ? TimeSpan.Zero : poll;
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (_limiter.TryPass("cycle", out var suppressed))
            {
                NotificationLog.CycleFailed(logger, ex.GetType().Name, suppressed);
            }

            _backoff = _backoff == TimeSpan.Zero ? TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(Math.Min(_backoff.TotalSeconds * 2, 30));
            return _backoff > poll ? _backoff : poll;
        }
    }
}
