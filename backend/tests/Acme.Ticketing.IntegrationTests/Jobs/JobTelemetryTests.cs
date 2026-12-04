using System.Diagnostics.Metrics;
using Acme.Ticketing.Application.Jobs;
using Microsoft.Extensions.DependencyInjection;

namespace Acme.Ticketing.IntegrationTests.Jobs;

/// <summary>US4-3, US4-4, FR-418, research R78: counters, histogram and gauges carry the right values and only the allowed tags (T051).</summary>
public sealed class JobTelemetryTests : JobTestBase
{
    private sealed record Sample(string Instrument, double Value, Dictionary<string, string> Tags);

    private static MeterListener Listen(List<Sample> samples)
    {
        var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == JobTelemetry.MeterName)
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((i, v, t, _) => samples.Add(new(i.Name, v, ToDictionary(t))));
        listener.SetMeasurementEventCallback<int>((i, v, t, _) => samples.Add(new(i.Name, v, ToDictionary(t))));
        listener.SetMeasurementEventCallback<double>((i, v, t, _) => samples.Add(new(i.Name, v, ToDictionary(t))));
        listener.Start();
        return listener;
    }

    private static Dictionary<string, string> ToDictionary(ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        var result = new Dictionary<string, string>();
        foreach (var tag in tags)
        {
            result[tag.Key] = tag.Value?.ToString() ?? string.Empty;
        }

        return result;
    }

    [Fact]
    public async Task Runs_items_duration_and_gauges_report_what_a_run_did()
    {
        var samples = new List<Sample>();
        using var listener = Listen(samples);
        var (eventId, typeId) = await ArrangeEventAsync();
        await InsertAwaitingAsync(eventId, typeId, 30);
        await InsertAwaitingAsync(eventId, typeId, 40);
        var telemetry = Factory.Services.GetRequiredService<JobTelemetry>();

        var service = CreateJobService(JobsOptions.OrderExpiryName, LoopSettings());
        await service.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            await WaitUntilAsync(async () => await LeaseAsync(JobsOptions.OrderExpiryName, "last_result") == "success");
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }

        telemetry.RecordRun("payment-settlement", JobRunOutcome.Failed, TimeSpan.FromSeconds(1), null, DateTimeOffset.UtcNow, 3);
        telemetry.RecordRun("idempotency-purge", JobRunOutcome.Aborted, TimeSpan.FromSeconds(1), new JobRunResult(0, 0, 1, 2, true), DateTimeOffset.UtcNow, 0);
        listener.RecordObservableInstruments();

        samples.Single(s => s.Instrument == "jobs.runs" && s.Tags["job"] == "order-expiry").Tags["result"].ShouldBe("success");
        samples.Single(s => s.Instrument == "jobs.runs" && s.Tags["job"] == "payment-settlement").Tags["result"].ShouldBe("failed");
        samples.Single(s => s.Instrument == "jobs.runs" && s.Tags["job"] == "idempotency-purge").Tags["result"].ShouldBe("aborted");
        samples.Where(s => s.Instrument == "jobs.items" && s.Tags["job"] == "order-expiry")
            .ToDictionary(s => s.Tags["outcome"], s => s.Value).ShouldBe(new Dictionary<string, double> { ["found"] = 2, ["changed"] = 2 });
        samples.Where(s => s.Instrument == "jobs.items" && s.Tags["job"] == "idempotency-purge")
            .ToDictionary(s => s.Tags["outcome"], s => s.Value).ShouldBe(new Dictionary<string, double> { ["skipped"] = 1, ["failed"] = 2 });
        samples.Count(s => s.Instrument == "jobs.run.duration").ShouldBe(3);
        samples.Single(s => s.Instrument == "jobs.consecutive_failures" && s.Tags["job"] == "payment-settlement").Value.ShouldBe(3);
        samples.Where(s => s.Instrument == "jobs.last_run_timestamp").Select(s => s.Tags["job"]).ShouldBe(["order-expiry", "payment-settlement", "idempotency-purge"], ignoreOrder: true);
        samples.SelectMany(s => s.Tags.Keys).Distinct().ShouldBeSubsetOf(["job", "result", "outcome"]);
    }

    [Fact]
    public async Task The_completed_line_gives_the_job_the_counts_the_duration_and_the_outcome()
    {
        var service = CreateJobService(JobsOptions.OrderExpiryName, LoopSettings());
        await service.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            await WaitUntilAsync(async () => await LeaseAsync(JobsOptions.OrderExpiryName, "last_result") == "success");
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }

        var line = Factory.Logs.Events.Select(e => e.RenderMessage()).Single(m => m.Contains("run completed", StringComparison.Ordinal));
        line.ShouldContain("order-expiry");
        line.ShouldContain("found 0, changed 0, skipped 0, failed 0");
        line.ShouldContain("took ");
        line.ShouldContain("aborted=False");
    }
}
