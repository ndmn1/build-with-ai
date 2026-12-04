using Acme.Ticketing.Application.Jobs;
using Acme.Ticketing.Application.Orders;
using Microsoft.Extensions.DependencyInjection;

namespace Acme.Ticketing.IntegrationTests.Jobs;

/// <summary>US3-4, FR-416, FR-417, research R74: a stop in the middle of a run aborts between items and hands the job over (T045).</summary>
public sealed class ShutdownTests : JobTestBase
{
    private const string Job = JobsOptions.OrderExpiryName;

    protected override void ConfigureTestServices(IServiceCollection services) =>
        services.AddScoped<IOrderSettlement>(sp => new SlowSettlement(ActivatorUtilities.CreateInstance<OrderSettlement>(sp)));

    [Fact]
    public async Task A_stop_in_the_middle_of_a_run_aborts_between_orders_releases_the_lease_and_the_next_start_finishes_the_work()
    {
        for (var iteration = 0; iteration < 5; iteration++)
        {
            await Factory.ResetDatabaseAsync();
            Factory.Logs.Clear();
            var (eventId, typeId) = await ArrangeEventAsync(quantity: 10_000);
            var orders = new List<Guid>();
            for (var n = 0; n < 20; n++)
            {
                orders.Add(await InsertAwaitingAsync(eventId, typeId, 30, quantity: 1));
            }

            var service = CreateJobService(Job, LoopSettings());
            await service.StartAsync(TestContext.Current.CancellationToken);
            await WaitUntilAsync(async () => await CountAsync("SELECT count(*) FROM orders WHERE status = 'expired'") >= 1, because: "no order was handled");

            var watch = System.Diagnostics.Stopwatch.StartNew();
            await service.StopAsync(CancellationToken.None);

            watch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(10), $"iteration {iteration}");
            (await LeaseAsync(Job, "last_result")).ShouldBe("aborted");
            (await LeaseAsync(Job, "holder_id")).ShouldBeNull();
            (await ScalarSecondsUntilDueAsync()).ShouldBeLessThan(1);
            Factory.Logs.Events.ShouldContain(e => e.RenderMessage().Contains("aborted=True", StringComparison.OrdinalIgnoreCase));
            var done = await CountAsync("SELECT count(*) FROM orders WHERE status = 'expired'");
            done.ShouldBeLessThan(20);
            (await CountAsync("SELECT count(*) FROM audit_records WHERE action = 'order.expired'")).ShouldBe(done);

            var next = CreateJobService(Job, LoopSettings());
            await next.StartAsync(TestContext.Current.CancellationToken);
            try
            {
                await WaitUntilAsync(async () => await CountAsync("SELECT count(*) FROM orders WHERE status = 'expired'") == orders.Count, TimeSpan.FromSeconds(30));
            }
            finally
            {
                await next.StopAsync(CancellationToken.None);
            }
        }
    }

    private Task<double> ScalarSecondsUntilDueAsync() =>
        Infrastructure.OrderTestHelpers.ScalarAsync<double>(ConnectionString, "SELECT extract(epoch FROM next_due_at - now()) FROM job_leases WHERE name = 'order-expiry'");

    private sealed class SlowSettlement(IOrderSettlement inner) : IOrderSettlement
    {
        public Task<SettlementResult> ResolvePendingPaymentAsync(Guid orderId, string? attendeeId, CancellationToken cancellationToken) =>
            inner.ResolvePendingPaymentAsync(orderId, attendeeId, cancellationToken);

        public async Task<SettlementResult> ExpireAsync(Guid orderId, DateTimeOffset now, CancellationToken cancellationToken)
        {
            await Task.Delay(150, CancellationToken.None);
            return await inner.ExpireAsync(orderId, now, cancellationToken);
        }

        public Task SendReversalAsync(Guid orderId, Guid reversalId, CancellationToken cancellationToken) =>
            inner.SendReversalAsync(orderId, reversalId, cancellationToken);
    }
}
