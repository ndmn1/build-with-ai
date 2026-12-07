using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Application.Notifications;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Application.Jobs;

/// <summary>What one run of the messaging purge removed, per table (research R120).</summary>
public sealed record MessagingPurgeCounts(int Outbox, int Consumed, int Dead, int NotificationMessages, int DailyCounts, int SoldOutMarks)
{
    public int Total => Outbox + Consumed + Dead + NotificationMessages + DailyCounts + SoldOutMarks;
}

/// <summary>Retention periods the purge applies, read from the validated settings.</summary>
public sealed record MessagingRetention(
    TimeSpan Outbox,
    TimeSpan Consumed,
    TimeSpan Dead,
    TimeSpan NotificationRecords,
    TimeSpan DailyCounts);

/// <summary>
/// Deletes messaging and notification records past their retention (research R120). Unpublished outbox rows are never deleted.
/// Ignores tenants on purpose, like the idempotency purge.
/// </summary>
public interface IMessagingPurger
{
    /// <summary>Deletes at most <paramref name="batchSize"/> rows of each table, in short chunks.</summary>
    Task<MessagingPurgeCounts> PurgeAsync(MessagingRetention retention, int batchSize, DateTimeOffset now, CancellationToken cancellationToken);
}

/// <summary>
/// A batch job (research R120, FR-1209): removes published outbox rows, consumed records, dead events, finished notification
/// records, old daily counters and sold-out marks of deleted ticket types past their retention. Logs counts only. It is
/// scheduled only while <c>Messaging:Enabled</c> is true.
/// </summary>
public sealed class MessagingPurgeJob(
    IMessagingPurger purger,
    IOptions<MessagingOptions> messaging,
    IOptions<NotificationOptions> notifications,
    IJobEvents events) : IBackgroundJob
{
    /// <summary>Daily notification counters are kept this long, whatever the record retention.</summary>
    public static readonly TimeSpan DailyCountRetention = TimeSpan.FromDays(40);

    public string Name => JobsOptions.MessagingPurgeName;

    public async Task<JobRunResult> RunAsync(JobRun run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);
        var m = messaging.Value;
        var retention = new MessagingRetention(
            TimeSpan.FromDays(m.Outbox.RetentionDays),
            TimeSpan.FromDays(m.Consumers.ConsumedRetentionDays),
            TimeSpan.FromDays(m.Consumers.DeadRetentionDays),
            TimeSpan.FromDays(notifications.Value.RecordRetentionDays),
            DailyCountRetention);
        var counts = await purger.PurgeAsync(retention, run.BatchSize, run.Now, cancellationToken);
        events.MessagingPurged(counts);
        return new JobRunResult(counts.Total, counts.Total, 0, 0, cancellationToken.IsCancellationRequested);
    }
}
