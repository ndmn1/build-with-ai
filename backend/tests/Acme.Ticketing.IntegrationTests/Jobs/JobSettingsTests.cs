using Acme.Ticketing.IntegrationTests.Infrastructure;
using static Acme.Ticketing.IntegrationTests.Infrastructure.OrderTestHelpers;

namespace Acme.Ticketing.IntegrationTests.Jobs;

/// <summary>
/// US4-1, US4-2, FR-419, research R77: jobs can be switched off per job or per copy, and the API still serves. Invalid values
/// are covered by <c>StartupValidationTests</c> (the Jobs theory rows and the lease rule).
/// </summary>
public sealed class JobSettingsTests
{
    private static ApiFactory Create(params (string Key, string Value)[] settings) =>
        new(new ApiFactoryOptions { Settings = settings.ToDictionary(s => s.Key, s => (string?)s.Value) });

    private static async Task<long> LeaseRowsAsync(ApiFactory factory) =>
        await ScalarAsync<long>(factory.ConnectionString, "SELECT count(*) FROM job_leases WHERE name <> 'messaging-purge'");

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (!await condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("The condition did not hold in time.");
            }

            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task One_job_switched_off_never_runs_while_the_others_do_and_one_line_says_so()
    {
        await using var factory = Create(
            ("Jobs:Enabled", "true"),
            ("Jobs:PaymentSettlement:Enabled", "false"),
            ("Jobs:OrderExpiry:IntervalSeconds", "5"),
            ("Jobs:IdempotencyPurge:IntervalSeconds", "5"));
        using var client = factory.CreateClient();
        await factory.ResetDatabaseAsync();

        await WaitUntilAsync(async () => await LeaseRowsAsync(factory) == 2);

        (await ScalarAsync<long>(factory.ConnectionString, "SELECT count(*) FROM job_leases WHERE name = 'payment-settlement'")).ShouldBe(0);
        factory.Logs.Events.Count(e => e.RenderMessage().Contains("payment-settlement", StringComparison.Ordinal)
            && e.RenderMessage().Contains("switched off", StringComparison.Ordinal)).ShouldBe(1);
        (await client.GetAsync("/health/live", TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task With_the_master_switch_off_no_job_runs_one_line_says_so_and_the_api_serves_requests()
    {
        await using var factory = Create(("Jobs:Enabled", "false"));
        using var client = factory.CreateClient();
        await factory.ResetDatabaseAsync();

        await Task.Delay(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        (await LeaseRowsAsync(factory)).ShouldBe(0);
        var jobLines = factory.Logs.Events.Where(e => e.RenderMessage().Contains("job", StringComparison.OrdinalIgnoreCase)
            && e.Properties.TryGetValue("SourceContext", out var source) && source.ToString().Contains("Jobs", StringComparison.Ordinal)).ToList();
        jobLines.Select(e => e.RenderMessage()).ShouldBe(["Background jobs are off in this instance"]);
        (await client.GetAsync("/health/ready", TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
    }
}
