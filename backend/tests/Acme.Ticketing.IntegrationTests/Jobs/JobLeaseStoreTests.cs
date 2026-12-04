using Acme.Ticketing.Application.Jobs;
using Acme.Ticketing.Infrastructure.Jobs;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Acme.Ticketing.IntegrationTests.Jobs;

/// <summary><c>contracts/job-coordination.md</c> "Lease and schedule", research R69 (T008).</summary>
public sealed class JobLeaseStoreTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    private const string Job = "order-expiry";

    private Task<LeaseAcquisition> AcquireAsync(string holder, string job = Job) =>
        WithStoreAsync(s => s.TryAcquireAsync(job, holder, CancellationToken.None));

    private async Task<T> WithStoreAsync<T>(Func<IJobLeaseStore, Task<T>> action)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<IJobLeaseStore>());
    }

    private Task ReleaseAsync(string holder, JobRunOutcome result, TimeSpan nextDueIn) =>
        WithStoreAsync(async s =>
        {
            await s.ReleaseAsync(Job, holder, result, nextDueIn, CancellationToken.None);
            return 0;
        });

    private Task<string> ReadAsync(string column) =>
        OrderTestHelpers.ScalarAsync<string>(Factory.ConnectionString, $"SELECT {column}::text FROM job_leases WHERE name = '{Job}'");

    [Fact]
    public async Task The_first_acquire_creates_the_row_and_a_job_due_now_is_acquired()
    {
        var result = await AcquireAsync("copy-a");

        result.ShouldBeOfType<LeaseAcquisition.Acquired>();
        (await ReadAsync("holder_id")).ShouldBe("copy-a");
        (await ReadAsync("consecutive_failures")).ShouldBe("0");
        (await ReadAsync("created_by")).ShouldBe("system");
        (await ReadAsync("version")).ShouldBe("1");
    }

    [Fact]
    public async Task A_second_holder_straight_after_is_told_the_job_is_held()
    {
        await AcquireAsync("copy-a");

        var result = await AcquireAsync("copy-b");

        var held = result.ShouldBeOfType<LeaseAcquisition.Held>();
        held.Wait.ShouldBeGreaterThan(TimeSpan.FromSeconds(100));
        held.Wait.ShouldBeLessThanOrEqualTo(TimeSpan.FromSeconds(120));
    }

    [Fact]
    public async Task The_same_holder_after_release_before_the_next_due_time_is_told_not_due()
    {
        await AcquireAsync("copy-a");
        await ReleaseAsync("copy-a", JobRunOutcome.Success, TimeSpan.FromMinutes(5));

        var result = await AcquireAsync("copy-a");

        var notDue = result.ShouldBeOfType<LeaseAcquisition.NotDue>();
        notDue.Wait.ShouldBeGreaterThan(TimeSpan.FromMinutes(4));
        (await AcquireAsync("copy-b")).ShouldBeOfType<LeaseAcquisition.NotDue>();
    }

    [Fact]
    public async Task A_released_job_that_is_due_again_is_acquired_by_another_holder()
    {
        await AcquireAsync("copy-a");
        await ReleaseAsync("copy-a", JobRunOutcome.Success, TimeSpan.Zero);

        (await AcquireAsync("copy-b")).ShouldBeOfType<LeaseAcquisition.Acquired>();
    }

    [Fact]
    public async Task A_lapsed_lease_is_taken_over_by_another_holder()
    {
        await AcquireAsync("copy-a");
        await OrderTestHelpers.ExecuteAsync(Factory.ConnectionString, $"UPDATE job_leases SET lease_expires_at = now() - interval '1 second' WHERE name = '{Job}'");

        (await AcquireAsync("copy-b")).ShouldBeOfType<LeaseAcquisition.Acquired>();
        (await ReadAsync("holder_id")).ShouldBe("copy-b");
    }

    [Fact]
    public async Task Renew_extends_the_lease_only_for_the_holder_and_fails_after_a_takeover()
    {
        await AcquireAsync("copy-a");
        await OrderTestHelpers.ExecuteAsync(Factory.ConnectionString, $"UPDATE job_leases SET lease_expires_at = now() + interval '5 seconds' WHERE name = '{Job}'");

        (await WithStoreAsync(s => s.RenewAsync(Job, "copy-a", CancellationToken.None))).ShouldBeTrue();
        (await OrderTestHelpers.ScalarAsync<double>(Factory.ConnectionString, $"SELECT extract(epoch FROM lease_expires_at - now()) FROM job_leases WHERE name = '{Job}'"))
            .ShouldBeGreaterThan(100);
        (await WithStoreAsync(s => s.RenewAsync(Job, "copy-b", CancellationToken.None))).ShouldBeFalse();

        await OrderTestHelpers.ExecuteAsync(Factory.ConnectionString, $"UPDATE job_leases SET lease_expires_at = now() - interval '1 second' WHERE name = '{Job}'");
        await AcquireAsync("copy-b");

        (await WithStoreAsync(s => s.RenewAsync(Job, "copy-a", CancellationToken.None))).ShouldBeFalse();
    }

    [Fact]
    public async Task Release_by_a_non_holder_changes_nothing()
    {
        await AcquireAsync("copy-a");

        await ReleaseAsync("copy-b", JobRunOutcome.Failed, TimeSpan.FromHours(1));

        (await ReadAsync("holder_id")).ShouldBe("copy-a");
        (await ReadAsync("consecutive_failures")).ShouldBe("0");
        (await ReadAsync("last_result")).ShouldBeNull();
    }

    [Fact]
    public async Task Release_records_the_result_the_next_due_time_and_counts_failed_runs_in_a_row()
    {
        await AcquireAsync("copy-a");
        await ReleaseAsync("copy-a", JobRunOutcome.Failed, TimeSpan.Zero);
        (await ReadAsync("last_result")).ShouldBe("failed");
        (await ReadAsync("consecutive_failures")).ShouldBe("1");
        (await ReadAsync("holder_id")).ShouldBeNull();

        await AcquireAsync("copy-a");
        await ReleaseAsync("copy-a", JobRunOutcome.Failed, TimeSpan.Zero);
        (await ReadAsync("consecutive_failures")).ShouldBe("2");
        (await WithStoreAsync(s => s.GetConsecutiveFailuresAsync(Job, CancellationToken.None))).ShouldBe(2);

        await AcquireAsync("copy-a");
        await ReleaseAsync("copy-a", JobRunOutcome.Aborted, TimeSpan.Zero);
        (await ReadAsync("last_result")).ShouldBe("aborted");
        (await ReadAsync("consecutive_failures")).ShouldBe("2");

        await AcquireAsync("copy-a");
        await ReleaseAsync("copy-a", JobRunOutcome.Failed, TimeSpan.Zero);
        (await ReadAsync("consecutive_failures")).ShouldBe("3");
        await AcquireAsync("copy-a");
        await ReleaseAsync("copy-a", JobRunOutcome.Success, TimeSpan.FromSeconds(90));
        (await ReadAsync("last_result")).ShouldBe("success");
        (await ReadAsync("consecutive_failures")).ShouldBe("0");
        (await OrderTestHelpers.ScalarAsync<double>(Factory.ConnectionString, $"SELECT extract(epoch FROM next_due_at - now()) FROM job_leases WHERE name = '{Job}'"))
            .ShouldBeInRange(60, 91);
        (await ReadAsync("last_finished_at")).ShouldNotBeNull();
    }

    [Fact]
    public async Task Consecutive_failures_of_a_job_that_never_ran_is_zero()
    {
        (await WithStoreAsync(s => s.GetConsecutiveFailuresAsync("never-ran", CancellationToken.None))).ShouldBe(0);
    }

    [Fact]
    public async Task Two_stores_racing_for_one_due_job_give_exactly_one_winner_in_every_round()
    {
        for (var round = 0; round < 50; round++)
        {
            var job = $"race-{round}";
            var results = await Task.WhenAll(
                Task.Run(() => AcquireAsync("copy-a", job)),
                Task.Run(() => AcquireAsync("copy-b", job)));

            results.Count(r => r is LeaseAcquisition.Acquired).ShouldBe(1, $"round {round}");
        }
    }

    [Fact]
    public async Task The_times_come_from_the_database_clock_not_the_application_clock()
    {
        await using var connection = new NpgsqlConnection(Factory.ConnectionString);
        await AcquireAsync("copy-a");

        var drift = await OrderTestHelpers.ScalarAsync<double>(
            Factory.ConnectionString,
            $"SELECT abs(extract(epoch FROM lease_expires_at - last_started_at) - 120) FROM job_leases WHERE name = '{Job}'");

        drift.ShouldBeLessThan(0.01);
    }
}
