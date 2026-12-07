using Microsoft.Extensions.Logging;

namespace Acme.Ticketing.Infrastructure.Jobs;

/// <summary>
/// Source-generated log messages of the jobs (<c>contracts/job-telemetry.md</c>, OBS-01). Parameters are identifiers,
/// counts and exception types only: never a buyer, a token or a payload (FR-410).
/// </summary>
internal static partial class JobLog
{
    public const string RunFailingAlertPrefix = "ALERT job-run-failing";

    public const string ItemFailingAlertPrefix = "ALERT job-item-failing";

    [LoggerMessage(EventId = 5001, Level = LogLevel.Error, Message = "ALERT job-run-failing: job {Job} failed {ConsecutiveFailures} runs in a row")]
    public static partial void JobRunFailing(ILogger logger, string job, int consecutiveFailures);

    [LoggerMessage(EventId = 5002, Level = LogLevel.Error, Message = "ALERT job-item-failing: job {Job} order {OrderId} of organizer {TenantId} failed {ConsecutiveFailures} times in a row ({ExceptionType})")]
    public static partial void JobItemFailing(ILogger logger, string job, Guid orderId, Guid tenantId, int consecutiveFailures, string exceptionType);

    [LoggerMessage(EventId = 5010, Level = LogLevel.Information, Message = "Background jobs are off in this instance")]
    public static partial void JobsDisabled(ILogger logger);

    [LoggerMessage(EventId = 5011, Level = LogLevel.Information, Message = "Job {Job} is switched off")]
    public static partial void JobDisabled(ILogger logger, string job);

    [LoggerMessage(EventId = 5012, Level = LogLevel.Debug, Message = "Job {Job} run {RunId} started")]
    public static partial void JobRunStarted(ILogger logger, string job, Guid runId);

    [LoggerMessage(EventId = 5013, Level = LogLevel.Information, Message = "Job {Job} run completed: found {Found}, changed {Changed}, skipped {Skipped}, failed {Failed}, took {DurationMs} ms, aborted={Aborted}")]
    public static partial void JobRunCompleted(ILogger logger, string job, int found, int changed, int skipped, int failed, long durationMs, bool aborted);

    [LoggerMessage(EventId = 5014, Level = LogLevel.Warning, Message = "Job {Job} run attempt {Attempt} failed ({ExceptionType}); retrying")]
    public static partial void JobRunRetrying(ILogger logger, string job, int attempt, string exceptionType);

    [LoggerMessage(EventId = 5015, Level = LogLevel.Error, Message = "Job {Job} run failed after {Attempt} attempts ({ExceptionType})")]
    public static partial void JobRunFailed(ILogger logger, Exception exception, string job, int attempt, string exceptionType);

    [LoggerMessage(EventId = 5016, Level = LogLevel.Warning, Message = "Job {Job} item {OrderId} of organizer {TenantId} failed")]
    public static partial void JobItemFailed(ILogger logger, Exception exception, string job, Guid orderId, Guid tenantId);

    [LoggerMessage(EventId = 5017, Level = LogLevel.Debug, Message = "Job {Job} skipped order {OrderId}: {Reason}")]
    public static partial void JobItemSkipped(ILogger logger, string job, Guid orderId, string reason);

    [LoggerMessage(EventId = 5018, Level = LogLevel.Warning, Message = "Job {Job} lost its lease; the run stops")]
    public static partial void JobLeaseLost(ILogger logger, string job);

    [LoggerMessage(EventId = 5019, Level = LogLevel.Information, Message = "Idempotency purge deleted {Deleted} records and {StaleFailures} stale job failure records")]
    public static partial void IdempotencyPurged(ILogger logger, int deleted, int staleFailures);

    [LoggerMessage(EventId = 5022, Level = LogLevel.Information, Message = "Messaging purge deleted {Outbox} outbox rows, {Consumed} consumed records, {Dead} dead events, {Notifications} notification records, {DailyCounts} daily counters and {SoldOutMarks} sold-out marks")]
    public static partial void MessagingPurged(ILogger logger, int outbox, int consumed, int dead, int notifications, int dailyCounts, int soldOutMarks);

    [LoggerMessage(EventId = 5020, Level = LogLevel.Warning, Message = "Job {Job} could not check its lease ({ExceptionType}); trying again later")]
    public static partial void JobLeaseCheckFailed(ILogger logger, string job, string exceptionType);

    [LoggerMessage(EventId = 5021, Level = LogLevel.Warning, Message = "Job {Job} could not release its lease ({ExceptionType}); the lease will lapse")]
    public static partial void JobLeaseReleaseFailed(ILogger logger, string job, string exceptionType);
}
