using Acme.Ticketing.Application.Orders;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Application.Jobs;

/// <summary>
/// Records the expiry of unpaid orders past their hold (FR-401, FR-406). It only discovers and calls
/// <see cref="IOrderSettlement.ExpireAsync"/>: every order rule stays in <c>Order</c> (FR-404).
/// </summary>
public sealed class ExpireOrdersJob(
    IJobWorkSource source,
    IJobLeaseStore leases,
    IJobItemFailureStore failures,
    ITenantScopeFactory scopes,
    IOptions<JobsOptions> options,
    IJobEvents events) : ItemJob(leases, failures, scopes, options, events)
{
    public override string Name => JobsOptions.OrderExpiryName;

    protected override Task<IReadOnlyList<JobItem>> DiscoverAsync(JobRun run, CancellationToken cancellationToken) =>
        source.FindExpirableOrdersAsync(run.Now, run.Now - run.Skew, run.BatchSize, cancellationToken);

    protected override Task<SettlementResult> HandleAsync(IServiceProvider scope, JobItem item, JobRun run, CancellationToken cancellationToken) =>
        scope.GetRequiredService<IOrderSettlement>().ExpireAsync(item.ItemId, run.Now - run.Skew, cancellationToken);
}
