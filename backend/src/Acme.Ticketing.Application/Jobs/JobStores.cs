namespace Acme.Ticketing.Application.Jobs;

/// <summary>The outcome of trying to take a job (<c>contracts/job-coordination.md</c>).</summary>
public abstract record LeaseAcquisition
{
    /// <summary>This copy holds the job and may run it.</summary>
    public sealed record Acquired : LeaseAcquisition;

    /// <summary>The job is not due before <paramref name="At"/>, which is <paramref name="Wait"/> away by the database clock.</summary>
    public sealed record NotDue(DateTimeOffset At, TimeSpan Wait) : LeaseAcquisition;

    /// <summary>Another copy holds the job until <paramref name="Until"/>, which is <paramref name="Wait"/> away by the database clock.</summary>
    public sealed record Held(DateTimeOffset Until, TimeSpan Wait) : LeaseAcquisition;
}

/// <summary>The lease and schedule row of each job (research R69). Times come from the database clock.</summary>
public interface IJobLeaseStore
{
    Task<LeaseAcquisition> TryAcquireAsync(string name, string holderId, CancellationToken cancellationToken);

    /// <summary>Extends the lease while <paramref name="holderId"/> holds it. False means the lease was lost.</summary>
    Task<bool> RenewAsync(string name, string holderId, CancellationToken cancellationToken);

    /// <summary>Releases the job, only when <paramref name="holderId"/> holds it. <paramref name="nextDueIn"/> is measured from the database clock.</summary>
    Task ReleaseAsync(string name, string holderId, JobRunOutcome result, TimeSpan nextDueIn, CancellationToken cancellationToken);

    /// <summary>The failed runs in a row of the job (0 when it has never run).</summary>
    Task<int> GetConsecutiveFailuresAsync(string name, CancellationToken cancellationToken);
}

/// <summary>Finds the items a job should visit: identifiers only, healthy first, oldest first (research R72).</summary>
public interface IJobWorkSource
{
    /// <summary>Orders awaiting payment whose hold and grace ended before <paramref name="expiredBefore"/>, with no charge in flight.</summary>
    Task<IReadOnlyList<JobItem>> FindExpirableOrdersAsync(DateTimeOffset now, DateTimeOffset expiredBefore, int batchSize, CancellationToken cancellationToken);

    /// <summary>Orders with an unknown or stale pending payment attempt, in any status.</summary>
    Task<IReadOnlyList<JobItem>> FindOrdersToSettleAsync(DateTimeOffset now, int staleSeconds, int batchSize, CancellationToken cancellationToken);
}

/// <summary>Remembers items that failed, with their backoff, so one poison item never starves the rest (research R72).</summary>
public interface IJobItemFailureStore
{
    /// <summary>Counts one more failure for the item and sets its next attempt. Returns the new consecutive count.</summary>
    Task<int> RecordFailureAsync(string jobName, Guid tenantId, Guid itemId, string errorType, CancellationToken cancellationToken);

    /// <summary>The item succeeded, was found settled, or lost a race: its failure record is removed.</summary>
    Task ClearAsync(string jobName, Guid tenantId, Guid itemId, CancellationToken cancellationToken);

    /// <summary>Deletes records not updated since <paramref name="olderThan"/>. Returns how many.</summary>
    Task<int> DeleteStaleAsync(DateTimeOffset olderThan, CancellationToken cancellationToken);
}

/// <summary>Deletes finished idempotency records past their retention (research R76). Never reads a stored response.</summary>
public interface IIdempotencyPurger
{
    /// <summary>Deletes at most <paramref name="batchSize"/> eligible records, in short chunks. Returns how many.</summary>
    Task<int> PurgeAsync(int batchSize, DateTimeOffset now, CancellationToken cancellationToken);
}

/// <summary>
/// Runs work for one organizer in a new DI scope: tenant set first, the run's correlation ID, the <c>system</c> actor
/// (research R70, R80). The scope is disposed when the work ends.
/// </summary>
public interface ITenantScopeFactory
{
    Task<T> RunAsync<T>(Guid tenantId, string correlationId, Func<IServiceProvider, Task<T>> work);
}
