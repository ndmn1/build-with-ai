namespace Acme.Ticketing.Application.Jobs;

/// <summary>
/// A batch job (research R70, R76): deletes finished idempotency records past their retention, so the personal data in
/// stored responses doesn't outlive it, then job failure records not updated for a week. It has no tenant items and logs
/// counts only (FR-408–FR-410).
/// </summary>
public sealed class PurgeIdempotencyJob(
    IIdempotencyPurger purger,
    IJobItemFailureStore failures,
    IJobEvents events) : IBackgroundJob
{
    public static readonly TimeSpan StaleFailureAge = TimeSpan.FromDays(7);

    public string Name => JobsOptions.IdempotencyPurgeName;

    public async Task<JobRunResult> RunAsync(JobRun run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);
        var deleted = await purger.PurgeAsync(run.BatchSize, run.Now, cancellationToken);
        var stale = await failures.DeleteStaleAsync(run.Now - StaleFailureAge, cancellationToken);
        events.IdempotencyPurged(deleted, stale);
        var total = deleted + stale;
        return new JobRunResult(total, total, 0, 0, cancellationToken.IsCancellationRequested);
    }
}
