namespace Acme.Ticketing.Application.Jobs;

/// <summary>What the host tells a job about one run (data-model.md "Job abstractions").</summary>
/// <param name="RunId">Identifies the run.</param>
/// <param name="CorrelationId">The run's correlation ID: in every log line and every audit record the run writes.</param>
/// <param name="JobName">The job's name.</param>
/// <param name="HolderId">The copy that holds the lease, for renewing it.</param>
/// <param name="Now">The run's start, from the <see cref="TimeProvider"/>.</param>
/// <param name="BatchSize">The most items the run may handle.</param>
/// <param name="Skew">The clock skew tolerance for order times (research R75).</param>
public sealed record JobRun(Guid RunId, string CorrelationId, string JobName, string HolderId, DateTimeOffset Now, int BatchSize, TimeSpan Skew);

/// <summary>Counts of one run (FR-418) and whether a shutdown or a lost lease stopped it early.</summary>
public sealed record JobRunResult(int Found, int Changed, int Skipped, int Failed, bool Aborted)
{
    public static JobRunResult Empty { get; } = new(0, 0, 0, 0, false);
}

/// <summary>How a run ended, as stored in the lease row (<c>last_result</c>) and tagged on <c>jobs.runs</c>.</summary>
public enum JobRunOutcome
{
    Success,
    Failed,
    Aborted,
}

/// <summary>What the host needs to schedule one job.</summary>
public sealed record JobDefinition(string Name, Type JobType, bool Enabled, TimeSpan Interval, int BatchSize);

/// <summary>One thing a job found: only identifiers, never a personal field (research R70).</summary>
public sealed record JobItem(Guid TenantId, Guid ItemId);
