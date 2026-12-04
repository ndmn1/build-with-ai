using Acme.Ticketing.Application.Jobs;
using Acme.Ticketing.Infrastructure.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.IntegrationTests.Jobs;

/// <summary>US4-5, FR-423, research R79: a failing or switched-off job never takes the API out of rotation (T050).</summary>
public sealed class JobReadinessTests : JobTestBase
{
    protected override void ConfigureTestServices(IServiceCollection services) =>
        services.AddScoped<IJobWorkSource>(_ => new AlwaysFailingWorkSource());

    [Fact]
    public async Task A_job_that_fails_on_every_run_leaves_readiness_and_liveness_green()
    {
        var service = CreateJobService(JobsOptions.OrderExpiryName, LoopSettings());
        await service.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            await WaitUntilAsync(async () => await LeaseAsync(JobsOptions.OrderExpiryName, "last_result") == "failed");
            using var client = Factory.CreateClient();

            (await client.GetAsync("/health/ready", TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
            (await client.GetAsync("/health/live", TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task No_health_check_is_registered_for_jobs()
    {
        var registrations = Factory.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations;

        registrations.ShouldNotBeEmpty();
        registrations.ShouldNotContain(r => r.Name.Contains("job", StringComparison.OrdinalIgnoreCase));
        using var client = Factory.CreateClient();
        (await client.GetAsync("/health/ready", TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
        await Task.CompletedTask;
    }

    private sealed class AlwaysFailingWorkSource : IJobWorkSource
    {
        public Task<IReadOnlyList<JobItem>> FindExpirableOrdersAsync(DateTimeOffset now, DateTimeOffset expiredBefore, int batchSize, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("database unreachable");

        public Task<IReadOnlyList<JobItem>> FindOrdersToSettleAsync(DateTimeOffset now, int staleSeconds, int batchSize, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("database unreachable");
    }
}
