using System.Diagnostics;
using Acme.Ticketing.Application.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Infrastructure.Jobs;

/// <summary>
/// Owns the schedule of one job (research R68, R73, R74, <c>contracts/job-coordination.md</c>). A loop, not a timer, so a
/// run that takes longer than its interval never overlaps itself: the next due time is measured from the end of the run, in
/// the lease row. It waits for <c>ApplicationStarted</c> first, so no run starts before the start-up checks (FR-419); takes
/// the job with the lease; runs it in its own DI scope with a run correlation ID in the log scope; retries a failed run with
/// growing waits while keeping the lease; and releases the lease at the end, under its own short token on shutdown.
/// </summary>
public sealed class JobHostedService(
    string jobName,
    Type jobType,
    Func<JobsOptions, JobOptions> selectOptions,
    IServiceScopeFactory scopeFactory,
    IHostApplicationLifetime lifetime,
    IOptions<JobsOptions> options,
    JobTelemetry telemetry,
    TimeProvider clock,
    ILogger<JobHostedService> logger) : BackgroundService
{
    public static readonly TimeSpan ReleaseTimeout = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan MaxIdleWait = TimeSpan.FromSeconds(30);

    private readonly string _holderId = $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid():N}";

    /// <summary>The job's name, for its lease row, logs and metrics.</summary>
    public string JobName => jobName;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        var job = selectOptions(settings);
        if (!settings.Enabled || !job.Enabled)
        {
            return;
        }

        try
        {
            await WaitForApplicationStartedAsync(stoppingToken);
            var interval = TimeSpan.FromSeconds(job.IntervalSeconds);
            while (!stoppingToken.IsCancellationRequested)
            {
                var wait = await TryRunOnceAsync(job, interval, stoppingToken);
                await Task.Delay(wait + Jitter(), stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down: the loop ends; a run in progress has already released its lease.
        }
    }

    private static TimeSpan Jitter() => TimeSpan.FromMilliseconds(Random.Shared.Next(0, 250));

    /// <summary>Takes the job if due and runs it. Returns how long to sleep before trying again.</summary>
    private async Task<TimeSpan> TryRunOnceAsync(JobOptions job, TimeSpan interval, CancellationToken stoppingToken)
    {
        LeaseAcquisition acquisition;
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            acquisition = await scope.ServiceProvider.GetRequiredService<IJobLeaseStore>().TryAcquireAsync(jobName, _holderId, stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            JobLog.JobLeaseCheckFailed(logger, jobName, ex.GetType().Name);
            return TimeSpan.FromSeconds(Math.Min(interval.TotalSeconds, MaxIdleWait.TotalSeconds));
        }

        switch (acquisition)
        {
            case LeaseAcquisition.NotDue notDue:
                return Bounded(notDue.Wait, interval);
            case LeaseAcquisition.Held held:
                return Bounded(held.Wait, interval);
            default:
                await RunAsync(job, interval, stoppingToken);
                return TimeSpan.Zero;
        }
    }

    private static TimeSpan Bounded(TimeSpan wait, TimeSpan interval)
    {
        var floor = TimeSpan.FromMilliseconds(100);
        return wait < floor ? floor : (wait > interval ? interval : wait);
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

    private async Task RunAsync(JobOptions job, TimeSpan interval, CancellationToken stoppingToken)
    {
        var settings = options.Value;
        var runId = Guid.CreateVersion7();
        var correlationId = runId.ToString("N");
        var startedAt = clock.GetUtcNow();
        var watch = Stopwatch.StartNew();
        using var logScope = logger.BeginScope(new Dictionary<string, object?> { ["CorrelationId"] = correlationId, ["Job"] = jobName });
        JobLog.JobRunStarted(logger, jobName, runId);

        var run = new JobRun(runId, correlationId, jobName, _holderId, startedAt, job.BatchSize, settings.Skew);
        JobRunResult? result = null;
        var outcome = JobRunOutcome.Success;
        Exception? lastError = null;
        var attempts = 0;
        for (var attempt = 1; attempt <= settings.RunRetryLimit + 1; attempt++)
        {
            attempts = attempt;
            try
            {
                await using var runScope = scopeFactory.CreateAsyncScope();
                var instance = (IBackgroundJob)runScope.ServiceProvider.GetRequiredService(jobType);
                result = await instance.RunAsync(run, stoppingToken);
                lastError = null;
                break;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                outcome = JobRunOutcome.Aborted;
                break;
            }
            catch (Exception ex)
            {
                lastError = ex;
                if (attempt > settings.RunRetryLimit)
                {
                    break;
                }

                JobLog.JobRunRetrying(logger, jobName, attempt, ex.GetType().Name);
                if (!await WaitKeepingLeaseAsync(JobBackoff.RunRetryWait(attempt, settings.RunRetryBaseSeconds), settings, stoppingToken))
                {
                    outcome = JobRunOutcome.Aborted;
                    lastError = null;
                    break;
                }
            }
        }

        if (lastError is not null)
        {
            outcome = JobRunOutcome.Failed;
            JobLog.JobRunFailed(logger, lastError, jobName, attempts, lastError.GetType().Name);
        }
        else if (outcome != JobRunOutcome.Aborted && result?.Aborted == true)
        {
            outcome = JobRunOutcome.Aborted;
        }

        var consecutiveFailures = await ReleaseAsync(outcome, interval);
        watch.Stop();
        telemetry.RecordRun(jobName, outcome, watch.Elapsed, result, startedAt, consecutiveFailures);
        var counted = result ?? JobRunResult.Empty;
        JobLog.JobRunCompleted(logger, jobName, counted.Found, counted.Changed, counted.Skipped, counted.Failed, watch.ElapsedMilliseconds, outcome == JobRunOutcome.Aborted);
        if (outcome == JobRunOutcome.Failed && consecutiveFailures >= settings.RunFailuresBeforeAlert && consecutiveFailures % settings.RunFailuresBeforeAlert == 0)
        {
            JobLog.JobRunFailing(logger, jobName, consecutiveFailures);
        }
    }

    /// <summary>Waits between run attempts in slices, renewing the lease so it never lapses. False when stopping or the lease is lost.</summary>
    private async Task<bool> WaitKeepingLeaseAsync(TimeSpan wait, JobsOptions settings, CancellationToken stoppingToken)
    {
        var slice = TimeSpan.FromSeconds(Math.Max(1, settings.LeaseSeconds / 3.0));
        var remaining = wait;
        try
        {
            while (remaining > TimeSpan.Zero)
            {
                var step = remaining < slice ? remaining : slice;
                await Task.Delay(step, stoppingToken);
                remaining -= step;
                await using var scope = scopeFactory.CreateAsyncScope();
                if (!await scope.ServiceProvider.GetRequiredService<IJobLeaseStore>().RenewAsync(jobName, _holderId, stoppingToken))
                {
                    JobLog.JobLeaseLost(logger, jobName);
                    return false;
                }
            }

            return true;
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>
    /// Releases the lease under its own short token, so a cancelled run can still hand the job over. After a shutdown or a
    /// lost lease the job is due at once; otherwise one interval after the end of the run. Returns the failed runs in a row.
    /// </summary>
    private async Task<int> ReleaseAsync(JobRunOutcome outcome, TimeSpan interval)
    {
        using var timeout = new CancellationTokenSource(ReleaseTimeout);
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var leases = scope.ServiceProvider.GetRequiredService<IJobLeaseStore>();
            await leases.ReleaseAsync(jobName, _holderId, outcome, outcome == JobRunOutcome.Aborted ? TimeSpan.Zero : interval, timeout.Token);
            return await leases.GetConsecutiveFailuresAsync(jobName, timeout.Token);
        }
        catch (Exception ex)
        {
            JobLog.JobLeaseReleaseFailed(logger, jobName, ex.GetType().Name);
            return 0;
        }
    }
}
