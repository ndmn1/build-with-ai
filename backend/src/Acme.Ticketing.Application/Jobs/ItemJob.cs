using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Orders;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Application.Jobs;

/// <summary>
/// The loop of research R70: discover, then for each item stop if cancelled, renew the lease, run the handler in the item's
/// tenant scope, classify the result once and record it. An item's exception never fails the run (it becomes a failure
/// record with backoff, R72); a failure of discovery, of the lease renewal or of recording does, and propagates to the host
/// for the run retry (R73).
/// </summary>
public abstract class ItemJob(
    IJobLeaseStore leases,
    IJobItemFailureStore failures,
    ITenantScopeFactory scopes,
    IOptions<JobsOptions> options,
    IJobEvents events) : IBackgroundJob
{
    public abstract string Name { get; }

    public async Task<JobRunResult> RunAsync(JobRun run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);
        var items = await DiscoverAsync(run, cancellationToken);
        var changed = 0;
        var skipped = 0;
        var failed = 0;
        var aborted = false;

        foreach (var item in items)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                aborted = true;
                break;
            }

            if (!await leases.RenewAsync(Name, run.HolderId, cancellationToken))
            {
                events.LeaseLost(Name);
                aborted = true;
                break;
            }

            SettlementResult? result = null;
            Exception? error = null;
            try
            {
                result = await scopes.RunAsync(item.TenantId, run.CorrelationId, scope => HandleAsync(scope, item, run, cancellationToken));
            }
            catch (OperationCanceledException)
            {
                // A cancellation is never an item failure. The settlement calls run on the host's stopping token, which
                // fires before this run's own token, so the run's token may not be cancelled yet: an item cut off by a
                // shutdown must not get a failure row and a backoff.
                aborted = true;
                break;
            }
            catch (ConflictException conflict) when (conflict.IsConcurrentChange)
            {
                events.ItemSkipped(Name, item.ItemId, "lost-race");
                await failures.ClearAsync(Name, item.TenantId, item.ItemId, cancellationToken);
                skipped++;
                continue;
            }
            catch (Exception ex)
            {
                error = ex;
            }

            if (error is not null)
            {
                failed++;
                await RecordFailureAsync(item, error, cancellationToken);
                continue;
            }

            switch (result)
            {
                case SettlementResult.Changed:
                    changed++;
                    await failures.ClearAsync(Name, item.TenantId, item.ItemId, cancellationToken);
                    break;
                case SettlementResult.ProviderUnreachable:
                    skipped++;
                    events.ItemSkipped(Name, item.ItemId, "provider-unreachable");
                    break;
                default:
                    skipped++;
                    events.ItemSkipped(Name, item.ItemId, "settled");
                    await failures.ClearAsync(Name, item.TenantId, item.ItemId, cancellationToken);
                    break;
            }
        }

        return new JobRunResult(items.Count, changed, skipped, failed, aborted);
    }

    /// <summary>Finds at most <see cref="JobRun.BatchSize"/> items, as identifiers only.</summary>
    protected abstract Task<IReadOnlyList<JobItem>> DiscoverAsync(JobRun run, CancellationToken cancellationToken);

    /// <summary>Handles one item in its tenant scope by calling an Application service: it holds no order rule (FR-404).</summary>
    protected abstract Task<SettlementResult> HandleAsync(IServiceProvider scope, JobItem item, JobRun run, CancellationToken cancellationToken);

    private async Task RecordFailureAsync(JobItem item, Exception error, CancellationToken cancellationToken)
    {
        events.ItemFailed(Name, item.ItemId, item.TenantId, error);
        var type = error.GetType().Name;
        var count = await failures.RecordFailureAsync(Name, item.TenantId, item.ItemId, type, cancellationToken);
        var threshold = options.Value.ItemFailuresBeforeAlert;
        if (count >= threshold && count % threshold == 0)
        {
            events.ItemFailing(Name, item.ItemId, item.TenantId, count, type);
        }
    }
}
