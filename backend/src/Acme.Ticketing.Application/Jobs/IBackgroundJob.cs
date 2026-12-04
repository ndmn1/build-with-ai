namespace Acme.Ticketing.Application.Jobs;

/// <summary>One scheduled job (research R68). The host owns scheduling and the lease; the job owns what one run does.</summary>
public interface IBackgroundJob
{
    /// <summary>The job's name: its lease row, its log property <c>Job</c> and its metric tag.</summary>
    string Name { get; }

    Task<JobRunResult> RunAsync(JobRun run, CancellationToken cancellationToken);
}
