using Acme.Ticketing.Application.Jobs;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Jobs;

/// <summary>US3-1, SC-403, FR-415, research R69: two copies over one database never apply a change twice (T042).</summary>
public sealed class TwoCopiesTests : JobTestBase
{
    private const string Job = JobsOptions.OrderExpiryName;

    private async Task<List<Guid>> InsertDueOrdersAsync(int count)
    {
        var (eventId, typeId) = await ArrangeEventAsync(quantity: 10_000);
        var orders = new List<Guid>();
        for (var n = 0; n < count; n++)
        {
            orders.Add(await InsertAwaitingAsync(eventId, typeId, placedMinutesAgo: 30, quantity: 1));
        }

        return orders;
    }

    private async Task<bool> AllExpiredAsync(IReadOnlyList<Guid> orders) =>
        await CountAsync("SELECT count(*) FROM orders WHERE status = 'expired'") == orders.Count;

    [Fact]
    public async Task Two_copies_running_over_several_intervals_expire_each_order_once()
    {
        var first = CreateJobService(Job, LoopSettings());
        var second = CreateJobService(Job, LoopSettings());
        var orders = await InsertDueOrdersAsync(40);
        await first.StartAsync(TestContext.Current.CancellationToken);
        await second.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            await WaitUntilAsync(() => AllExpiredAsync(orders), because: "orders were not expired");
            await WaitUntilAsync(async () => await CountAsync("SELECT count(*) FROM job_leases WHERE name = 'order-expiry' AND last_result = 'success'") == 1);

            // A second round of due orders is handled by whichever copy is due next, still once each.
            orders.AddRange(await InsertDueOrdersAsync(10));
            await WaitUntilAsync(() => AllExpiredAsync(orders), because: "the second round was not expired");
        }
        finally
        {
            await first.StopAsync(CancellationToken.None);
            await second.StopAsync(CancellationToken.None);
        }

        foreach (var order in orders)
        {
            (await AuditActionsAsync(order)).Count(a => a == "order.expired").ShouldBe(1);
        }

        (await CountAsync("SELECT count(*) FROM job_leases WHERE name = 'order-expiry'")).ShouldBe(1);
    }

    [Fact]
    public async Task When_the_copy_that_ran_is_stopped_the_other_takes_over_straight_away()
    {
        var first = CreateJobService(Job, LoopSettings());
        var second = CreateJobService(Job, LoopSettings());
        await first.StartAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(async () => await LeaseAsync(Job, "last_result") == "success");
        await first.StopAsync(CancellationToken.None);
        (await LeaseAsync(Job, "holder_id")).ShouldBeNull();

        var orders = await InsertDueOrdersAsync(5);
        await second.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            // The first copy's last run left the next run one interval away; the second takes it then, and never doubles it.
            await WaitUntilAsync(() => AllExpiredAsync(orders), TimeSpan.FromSeconds(15), "the second copy did not take over");
        }
        finally
        {
            await second.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task A_copy_that_died_without_releasing_is_replaced_once_its_lease_lapses()
    {
        var orders = await InsertDueOrdersAsync(3);
        await ExecuteDeadHolderAsync();
        var survivor = CreateJobService(Job, LoopSettings());
        await survivor.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            await WaitUntilAsync(() => AllExpiredAsync(orders), TimeSpan.FromSeconds(20), "the lapsed lease was not taken over");
        }
        finally
        {
            await survivor.StopAsync(CancellationToken.None);
        }
    }

    private Task ExecuteDeadHolderAsync() =>
        OrderTestHelpers.ExecuteAsync(
            ConnectionString,
            $"""
            INSERT INTO job_leases (id, name, holder_id, lease_expires_at, next_due_at, last_started_at, consecutive_failures,
                                    version, created_at, created_by, updated_at, updated_by)
            VALUES (gen_random_uuid(), '{Job}', 'dead-copy', now() + interval '3 seconds', now() - interval '1 minute', now(), 0,
                    1, now(), 'system', now(), 'system')
            """);
}
