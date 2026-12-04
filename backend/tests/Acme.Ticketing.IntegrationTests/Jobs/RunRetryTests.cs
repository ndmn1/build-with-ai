using Acme.Ticketing.Application.Jobs;
using Acme.Ticketing.Infrastructure.Jobs;
using Microsoft.Extensions.DependencyInjection;

namespace Acme.Ticketing.IntegrationTests.Jobs;

/// <summary>US3-3, FR-413, FR-414, research R73: a failing run is retried, then logged, counted and alerted (T044).</summary>
public sealed class RunRetryTests : JobTestBase
{
    private static volatile bool _failDiscovery;

    protected override void ConfigureTestServices(IServiceCollection services) =>
        services.AddScoped<IJobWorkSource>(sp => new FlakyWorkSource(ActivatorUtilities.CreateInstance<EfJobWorkSource>(sp)));

    public override async ValueTask InitializeAsync()
    {
        _failDiscovery = true;
        await base.InitializeAsync();
    }

    private static string Job => JobsOptions.OrderExpiryName;

    private IReadOnlyList<string> Messages => [.. Factory.Logs.Events.Select(e => e.RenderMessage())];

    [Fact]
    public async Task A_failing_run_is_retried_with_growing_waits_then_logged_and_counted_once()
    {
        var service = CreateJobService(Job, LoopSettings(runRetryLimit: 2));
        await service.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            await WaitUntilAsync(async () => await LeaseAsync(Job, "last_result") == "failed", because: "the run never failed");
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }

        Messages.Count(m => m.Contains("retrying", StringComparison.Ordinal)).ShouldBe(2);
        Messages.Count(m => m.Contains("failed after 3 attempts", StringComparison.Ordinal)).ShouldBe(1);
        (await LeaseAsync(Job, "consecutive_failures")).ShouldBe("1");
    }

    [Fact]
    public async Task A_retry_limit_of_zero_means_one_attempt()
    {
        var service = CreateJobService(Job, LoopSettings(runRetryLimit: 0));
        await service.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            await WaitUntilAsync(async () => await LeaseAsync(Job, "last_result") == "failed");
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }

        Messages.ShouldNotContain(m => m.Contains("retrying", StringComparison.Ordinal));
        Messages.ShouldContain(m => m.Contains("failed after 1 attempts", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_alert_fires_at_the_configured_count_and_a_good_run_resets_the_count()
    {
        var service = CreateJobService(Job, LoopSettings(runRetryLimit: 0, runFailuresBeforeAlert: 2));
        await service.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            await WaitUntilAsync(async () => await LeaseAsync(Job, "consecutive_failures") == "2", TimeSpan.FromSeconds(40), "two failed runs");
            Messages.Count(m => m.StartsWith("ALERT job-run-failing", StringComparison.Ordinal)).ShouldBe(1);

            _failDiscovery = false;
            await WaitUntilAsync(async () => await LeaseAsync(Job, "last_result") == "success", TimeSpan.FromSeconds(40), "a good run");
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }

        (await LeaseAsync(Job, "consecutive_failures")).ShouldBe("0");
    }

    [Fact]
    public async Task A_failing_job_never_stops_the_service_or_another_job()
    {
        var failing = CreateJobService(Job, LoopSettings());
        var other = CreateJobService(JobsOptions.IdempotencyPurgeName, LoopSettings());
        await failing.StartAsync(TestContext.Current.CancellationToken);
        await other.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            await WaitUntilAsync(async () => await LeaseAsync(Job, "last_result") == "failed");
            await WaitUntilAsync(async () => await LeaseAsync(JobsOptions.IdempotencyPurgeName, "last_result") == "success");
            failing.ExecuteTask!.IsCompleted.ShouldBeFalse();
        }
        finally
        {
            await failing.StopAsync(CancellationToken.None);
            await other.StopAsync(CancellationToken.None);
        }
    }

    private sealed class FlakyWorkSource(IJobWorkSource inner) : IJobWorkSource
    {
        public Task<IReadOnlyList<JobItem>> FindExpirableOrdersAsync(DateTimeOffset now, DateTimeOffset expiredBefore, int batchSize, CancellationToken cancellationToken) =>
            _failDiscovery ? throw new InvalidOperationException("database unreachable") : inner.FindExpirableOrdersAsync(now, expiredBefore, batchSize, cancellationToken);

        public Task<IReadOnlyList<JobItem>> FindOrdersToSettleAsync(DateTimeOffset now, int staleSeconds, int batchSize, CancellationToken cancellationToken) =>
            inner.FindOrdersToSettleAsync(now, staleSeconds, batchSize, cancellationToken);
    }
}
