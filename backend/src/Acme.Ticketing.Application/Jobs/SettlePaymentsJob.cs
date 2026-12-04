using Acme.Ticketing.Application.Orders;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Application.Jobs;

/// <summary>
/// Settles unknown or stale payment outcomes with the provider (FR-402, FR-403): charges, refunds and reversals. It only
/// discovers and calls <see cref="IOrderSettlement.ResolvePendingPaymentAsync"/>, the code the request paths use (FR-404).
/// </summary>
public sealed class SettlePaymentsJob(
    IJobWorkSource source,
    IJobLeaseStore leases,
    IJobItemFailureStore failures,
    ITenantScopeFactory scopes,
    IOptions<JobsOptions> options,
    IOptions<OrdersOptions> ordersOptions,
    IJobEvents events) : ItemJob(leases, failures, scopes, options, events)
{
    public override string Name => JobsOptions.PaymentSettlementName;

    protected override Task<IReadOnlyList<JobItem>> DiscoverAsync(JobRun run, CancellationToken cancellationToken) =>
        source.FindOrdersToSettleAsync(run.Now, ordersOptions.Value.StalePaymentSeconds, run.BatchSize, cancellationToken);

    protected override Task<SettlementResult> HandleAsync(IServiceProvider scope, JobItem item, JobRun run, CancellationToken cancellationToken) =>
        scope.GetRequiredService<IOrderSettlement>().ResolvePendingPaymentAsync(item.ItemId, attendeeId: null, cancellationToken);
}
