using Acme.Ticketing.Application.Jobs;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Jobs;

/// <summary>Poison-item records and their backoff, research R72 (T009).</summary>
public sealed class JobItemFailureStoreTests : JobTestBase
{
    private const string Job = "payment-settlement";

    private static readonly Guid Tenant = TestData.OrganizerA;

    private Task<int> FailAsync(Guid item, string error = "InvalidOperationException", Guid? tenant = null) =>
        WithScopeAsync<IJobItemFailureStore, int>(s => s.RecordFailureAsync(Job, tenant ?? Tenant, item, error, CancellationToken.None));

    private Task<double> WaitSecondsAsync(Guid item) =>
        Task.FromResult(0d).ContinueWith(_ => OrderTestHelpers.ScalarAsync<double>(
            ConnectionString,
            "SELECT extract(epoch FROM next_attempt_at - last_failed_at) FROM job_item_failures WHERE item_id = @id",
            item)).Unwrap();

    [Fact]
    public async Task The_first_failure_creates_a_row_with_count_one_and_one_base_wait()
    {
        var item = Guid.CreateVersion7();

        (await FailAsync(item)).ShouldBe(1);

        (await WaitSecondsAsync(item)).ShouldBe(60);
        (await OrderTestHelpers.ScalarAsync<string>(ConnectionString, "SELECT created_by FROM job_item_failures WHERE item_id = @id", item)).ShouldBe("system");
    }

    [Fact]
    public async Task Repeated_failures_raise_the_count_and_double_the_wait_up_to_the_cap()
    {
        var item = Guid.CreateVersion7();
        var waits = new List<double>();

        for (var n = 1; n <= 8; n++)
        {
            (await FailAsync(item)).ShouldBe(n);
            waits.Add(await WaitSecondsAsync(item));
        }

        waits.ShouldBe([60, 120, 240, 480, 960, 1920, 3600, 3600]);
        (await CountAsync("SELECT count(*) FROM job_item_failures")).ShouldBe(1);
    }

    [Fact]
    public async Task The_last_error_keeps_only_the_type_name_cut_to_its_limit()
    {
        var item = Guid.CreateVersion7();

        await FailAsync(item, new string('E', 500));

        (await OrderTestHelpers.ScalarAsync<string>(ConnectionString, "SELECT last_error FROM job_item_failures WHERE item_id = @id", item)).Length.ShouldBe(200);
    }

    [Fact]
    public async Task Clear_deletes_the_record_and_a_new_failure_starts_again_at_one()
    {
        var item = Guid.CreateVersion7();
        await FailAsync(item);
        await FailAsync(item);

        await WithScopeAsync<IJobItemFailureStore, int>(async s =>
        {
            await s.ClearAsync(Job, Tenant, item, CancellationToken.None);
            return 0;
        });

        (await CountAsync("SELECT count(*) FROM job_item_failures")).ShouldBe(0);
        (await FailAsync(item)).ShouldBe(1);
    }

    [Fact]
    public async Task Delete_stale_removes_only_records_not_updated_for_seven_days()
    {
        var old = Guid.CreateVersion7();
        var recent = Guid.CreateVersion7();
        await FailAsync(old);
        await FailAsync(recent);
        await OrderTestHelpers.ExecuteAsync(ConnectionString, "UPDATE job_item_failures SET updated_at = now() - interval '8 days' WHERE item_id = @id", old);

        var deleted = await WithScopeAsync<IJobItemFailureStore, int>(s => s.DeleteStaleAsync(Clock.GetUtcNow().AddDays(-7), CancellationToken.None));

        deleted.ShouldBe(1);
        (await CountAsync("SELECT count(*) FROM job_item_failures WHERE item_id = @id", recent)).ShouldBe(1);
    }

    [Fact]
    public async Task A_record_carries_the_orders_tenant_and_one_tenants_failure_never_touches_anothers()
    {
        var item = Guid.CreateVersion7();

        (await FailAsync(item, tenant: TestData.OrganizerA)).ShouldBe(1);
        (await FailAsync(item, tenant: TestData.OrganizerB)).ShouldBe(1);
        (await FailAsync(item, tenant: TestData.OrganizerA)).ShouldBe(2);

        (await CountAsync("SELECT count(*) FROM job_item_failures WHERE item_id = @id", item)).ShouldBe(2);
        (await CountAsync($"SELECT consecutive_failures FROM job_item_failures WHERE tenant_id = '{TestData.OrganizerB}'")).ShouldBe(1);
    }
}
