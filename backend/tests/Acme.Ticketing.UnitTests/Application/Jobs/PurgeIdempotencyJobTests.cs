using Acme.Ticketing.Application.Jobs;
using NSubstitute;

namespace Acme.Ticketing.UnitTests.Application.Jobs;

/// <summary>Research R76: the purge job counts what it deleted and logs counts only (T037).</summary>
public sealed class PurgeIdempotencyJobTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);

    private readonly IIdempotencyPurger _purger = Substitute.For<IIdempotencyPurger>();
    private readonly IJobItemFailureStore _failures = Substitute.For<IJobItemFailureStore>();
    private readonly IJobEvents _events = Substitute.For<IJobEvents>();
    private readonly JobRun _run = new(Guid.CreateVersion7(), "corr", JobsOptions.IdempotencyPurgeName, "copy", Now, 5000, TimeSpan.Zero);

    [Fact]
    public async Task It_purges_the_batch_then_deletes_week_old_failure_records_and_returns_the_counts()
    {
        _purger.PurgeAsync(5000, Now, Arg.Any<CancellationToken>()).Returns(120);
        _failures.DeleteStaleAsync(Now.AddDays(-7), Arg.Any<CancellationToken>()).Returns(3);
        var job = new PurgeIdempotencyJob(_purger, _failures, _events);

        var result = await job.RunAsync(_run, TestContext.Current.CancellationToken);

        job.Name.ShouldBe("idempotency-purge");
        result.ShouldBe(new JobRunResult(123, 123, 0, 0, false));
        _events.Received(1).IdempotencyPurged(120, 3);
    }

    [Fact]
    public async Task A_cancelled_run_reports_aborted()
    {
        using var source = new CancellationTokenSource();
        _purger.PurgeAsync(default, default, default).ReturnsForAnyArgs(_ =>
        {
            source.Cancel();
            return 500;
        });
        var job = new PurgeIdempotencyJob(_purger, _failures, _events);

        var result = await job.RunAsync(_run, source.Token);

        result.Aborted.ShouldBeTrue();
    }
}
