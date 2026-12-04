namespace Acme.Ticketing.Application.Jobs;

/// <summary>One job's subsection of <c>Jobs</c> (research R77): <c>Enabled</c>, <c>IntervalSeconds</c> and <c>BatchSize</c>.</summary>
public sealed class JobOptions
{
    public const int MinIntervalSeconds = 5;

    public const int MaxIntervalSeconds = 86_400;

    /// <summary>False: that job's loop is not started and one line says so at start (US4-1).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Time from the end of a run to the next due time.</summary>
    public int IntervalSeconds { get; set; } = 60;

    /// <summary>The most items (or records) one run handles.</summary>
    public int BatchSize { get; set; } = 200;
}
