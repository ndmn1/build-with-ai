using Acme.Ticketing.Application.Jobs;

namespace Acme.Ticketing.UnitTests.Application.Jobs;

/// <summary><c>contracts/job-coordination.md</c> "Item order and backoff", research R72, R73 (T004).</summary>
public sealed class JobBackoffTests
{
    [Fact]
    public void Item_backoff_doubles_from_the_base_up_to_the_cap()
    {
        var waits = Enumerable.Range(1, 8).Select(n => JobBackoff.ItemBackoff(n, 60, 3600).TotalSeconds).ToArray();

        waits.ShouldBe([60, 120, 240, 480, 960, 1920, 3600, 3600]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(31)]
    [InlineData(64)]
    [InlineData(10_000)]
    [InlineData(int.MaxValue)]
    public void Item_backoff_never_overflows_and_stays_within_the_cap(int failures)
    {
        var wait = JobBackoff.ItemBackoff(failures, 3600, 86_400);

        wait.ShouldBeGreaterThanOrEqualTo(TimeSpan.FromSeconds(3600));
        wait.ShouldBeLessThanOrEqualTo(TimeSpan.FromSeconds(86_400));
    }

    [Fact]
    public void Run_retry_waits_double_from_the_base_and_stop_at_sixty_seconds()
    {
        var waits = Enumerable.Range(1, 8).Select(k => JobBackoff.RunRetryWait(k, 2).TotalSeconds).ToArray();

        waits.ShouldBe([2, 4, 8, 16, 32, 60, 60, 60]);
    }

    [Fact]
    public void Run_retry_wait_never_overflows()
    {
        JobBackoff.RunRetryWait(int.MaxValue, 60).ShouldBe(TimeSpan.FromSeconds(60));
    }
}
