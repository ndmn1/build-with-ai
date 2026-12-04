using System.Collections.Concurrent;
using System.Diagnostics.Metrics;

namespace Acme.Ticketing.Application.Jobs;

/// <summary>
/// The meter <c>Acme.Ticketing.Jobs</c> (research R78, <c>contracts/job-telemetry.md</c>). The only tag besides
/// <c>result</c> and <c>outcome</c> is <c>job</c>: never a tenant, order or user, so cardinality stays tiny and nothing
/// personal can leak.
/// </summary>
public sealed class JobTelemetry : IDisposable
{
    public const string MeterName = "Acme.Ticketing.Jobs";

    private readonly Meter _meter = new(MeterName);
    private readonly Counter<long> _runs;
    private readonly Counter<long> _items;
    private readonly Histogram<double> _duration;
    private readonly ConcurrentDictionary<string, long> _lastRun = new();
    private readonly ConcurrentDictionary<string, int> _consecutiveFailures = new();

    public JobTelemetry()
    {
        _runs = _meter.CreateCounter<long>("jobs.runs", description: "Finished job runs");
        _items = _meter.CreateCounter<long>("jobs.items", description: "Items found, changed, skipped and failed by job runs");
        _duration = _meter.CreateHistogram<double>("jobs.run.duration", unit: "s", description: "Duration of a job run");
        _meter.CreateObservableGauge(
            "jobs.last_run_timestamp",
            () => _lastRun.Select(p => new Measurement<long>(p.Value, new KeyValuePair<string, object?>("job", p.Key))),
            unit: "s",
            description: "Start of the last run in this copy (Unix seconds)");
        _meter.CreateObservableGauge(
            "jobs.consecutive_failures",
            () => _consecutiveFailures.Select(p => new Measurement<int>(p.Value, new KeyValuePair<string, object?>("job", p.Key))),
            description: "Failed runs in a row, as last read from the lease row");
    }

    /// <summary>Records a finished run.</summary>
    public void RecordRun(string job, JobRunOutcome outcome, TimeSpan duration, JobRunResult? result, DateTimeOffset startedAt, int consecutiveFailures)
    {
        var tag = new KeyValuePair<string, object?>("job", job);
        _runs.Add(1, tag, new KeyValuePair<string, object?>("result", ResultName(outcome)));
        _duration.Record(duration.TotalSeconds, tag);
        if (result is not null)
        {
            Item(job, "found", result.Found);
            Item(job, "changed", result.Changed);
            Item(job, "skipped", result.Skipped);
            Item(job, "failed", result.Failed);
        }

        _lastRun[job] = startedAt.ToUnixTimeSeconds();
        _consecutiveFailures[job] = consecutiveFailures;
    }

    public static string ResultName(JobRunOutcome outcome) => outcome switch
    {
        JobRunOutcome.Success => "success",
        JobRunOutcome.Failed => "failed",
        _ => "aborted",
    };

    public void Dispose() => _meter.Dispose();

    private void Item(string job, string outcome, int count)
    {
        if (count > 0)
        {
            _items.Add(count, new KeyValuePair<string, object?>("job", job), new KeyValuePair<string, object?>("outcome", outcome));
        }
    }
}
