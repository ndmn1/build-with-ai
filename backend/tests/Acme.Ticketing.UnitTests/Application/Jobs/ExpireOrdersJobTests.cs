using Acme.Ticketing.Application.Jobs;
using Acme.Ticketing.Application.Orders;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Acme.Ticketing.UnitTests.Application.Jobs;

/// <summary>The jobs only discover and call <see cref="IOrderSettlement"/>; they hold no order rule (FR-404, T027).</summary>
public sealed class ExpireOrdersJobTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Skew = TimeSpan.FromSeconds(5);

    private readonly IJobWorkSource _source = Substitute.For<IJobWorkSource>();
    private readonly IOrderSettlement _settlement = Substitute.For<IOrderSettlement>();
    private readonly IJobLeaseStore _leases = Substitute.For<IJobLeaseStore>();
    private readonly IJobItemFailureStore _failures = Substitute.For<IJobItemFailureStore>();
    private readonly IJobEvents _events = Substitute.For<IJobEvents>();
    private readonly IServiceProvider _scope = Substitute.For<IServiceProvider>();
    private readonly JobRun _run = new(Guid.CreateVersion7(), "corr", JobsOptions.OrderExpiryName, "copy", Now, 25, Skew);

    public ExpireOrdersJobTests()
    {
        _scope.GetService(typeof(IOrderSettlement)).Returns(_settlement);
        _leases.RenewAsync(default!, default!, default).ReturnsForAnyArgs(true);
    }

    [Fact]
    public async Task The_expiry_job_discovers_with_the_run_batch_size_and_skew_and_calls_expire_only()
    {
        var item = new JobItem(Guid.CreateVersion7(), Guid.CreateVersion7());
        _source.FindExpirableOrdersAsync(Now, Now - Skew, 25, Arg.Any<CancellationToken>()).Returns([item]);
        _settlement.ExpireAsync(item.ItemId, Now - Skew, Arg.Any<CancellationToken>()).Returns(SettlementResult.Changed);
        var job = new ExpireOrdersJob(_source, _leases, _failures, new ScopeFactory(_scope), Options.Create(new JobsOptions()), _events);

        var result = await job.RunAsync(_run, TestContext.Current.CancellationToken);

        job.Name.ShouldBe("order-expiry");
        result.ShouldBe(new JobRunResult(1, 1, 0, 0, false));
        await _settlement.Received(1).ExpireAsync(item.ItemId, Now - Skew, Arg.Any<CancellationToken>());
        await _settlement.DidNotReceiveWithAnyArgs().ResolvePendingPaymentAsync(default, default, default);
    }

    [Fact]
    public async Task The_settlement_job_discovers_with_the_stale_seconds_and_resolves_without_an_attendee()
    {
        var item = new JobItem(Guid.CreateVersion7(), Guid.CreateVersion7());
        _source.FindOrdersToSettleAsync(Now, 60, 25, Arg.Any<CancellationToken>()).Returns([item]);
        _settlement.ResolvePendingPaymentAsync(item.ItemId, null, Arg.Any<CancellationToken>()).Returns(SettlementResult.NothingToDo);
        var job = new SettlePaymentsJob(_source, _leases, _failures, new ScopeFactory(_scope), Options.Create(new JobsOptions()), Options.Create(new OrdersOptions()), _events);

        var result = await job.RunAsync(_run with { JobName = JobsOptions.PaymentSettlementName }, TestContext.Current.CancellationToken);

        job.Name.ShouldBe("payment-settlement");
        result.ShouldBe(new JobRunResult(1, 0, 1, 0, false));
        await _settlement.Received(1).ResolvePendingPaymentAsync(item.ItemId, null, Arg.Any<CancellationToken>());
        await _settlement.DidNotReceiveWithAnyArgs().ExpireAsync(default, default, default);
    }

    private sealed class ScopeFactory(IServiceProvider provider) : ITenantScopeFactory
    {
        public Task<T> RunAsync<T>(Guid tenantId, string correlationId, Func<IServiceProvider, Task<T>> work) => work(provider);
    }
}
