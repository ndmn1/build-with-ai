using Acme.Ticketing.Application.Jobs;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Orders;
using Acme.Ticketing.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Acme.Ticketing.Infrastructure.Jobs;

/// <summary>
/// <see cref="IJobWorkSource"/>: read-only discovery of the orders a job should visit (<c>contracts/order-settlement.md</c>
/// "Discovery"). It runs in a scope with no tenant, so it ignores only the named <c>Tenant</c> filter, keeps the soft-delete
/// filter and selects <c>(TenantId, Id)</c> and nothing else: no personal field is ever loaded (research R70, plan.md
/// Complexity Tracking). Order of work: no failure record first, then oldest, then ID, at most the batch size (R72).
/// </summary>
public sealed class EfJobWorkSource(TicketingDbContext dbContext) : IJobWorkSource
{
    public async Task<IReadOnlyList<JobItem>> FindExpirableOrdersAsync(
        DateTimeOffset now,
        DateTimeOffset expiredBefore,
        int batchSize,
        CancellationToken cancellationToken)
    {
        var at = Entity.UtcMicroseconds(now);
        var before = Entity.UtcMicroseconds(expiredBefore);
        var candidates = dbContext.Orders
            .IgnoreQueryFilters([TicketingDbContext.TenantFilter])
            .AsNoTracking()
            .Where(o => o.Status == OrderStatus.AwaitingPayment
                && o.HoldExpiresAt <= before
                && (o.PaymentGraceEndsAt == null || o.PaymentGraceEndsAt <= before)
                && !o.Payments.Any(p => p.Kind == PaymentKind.Charge
                    && (p.Outcome == PaymentOutcome.Pending || p.Outcome == PaymentOutcome.Unknown)));
        var failures = FailuresOf(JobsOptions.OrderExpiryName);
        return await (
            from o in candidates
            join f in failures on new { o.TenantId, ItemId = o.Id } equals new { f.TenantId, f.ItemId } into joined
            from f in joined.DefaultIfEmpty()
            where f == null || f.NextAttemptAt <= at
            orderby f == null ? 0 : 1, o.PaymentGraceEndsAt ?? o.HoldExpiresAt, o.Id
            select new JobItem(o.TenantId, o.Id))
            .Take(batchSize)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<JobItem>> FindOrdersToSettleAsync(
        DateTimeOffset now,
        int staleSeconds,
        int batchSize,
        CancellationToken cancellationToken)
    {
        var at = Entity.UtcMicroseconds(now);
        var staleBefore = at.AddSeconds(-staleSeconds);
        var candidates = dbContext.Orders
            .IgnoreQueryFilters([TicketingDbContext.TenantFilter])
            .AsNoTracking()
            .Where(o => o.Payments.Any(p => p.Outcome == PaymentOutcome.Unknown
                || (p.Outcome == PaymentOutcome.Pending && p.AttemptedAt < staleBefore)));
        var failures = FailuresOf(JobsOptions.PaymentSettlementName);
        return await (
            from o in candidates
            join f in failures on new { o.TenantId, ItemId = o.Id } equals new { f.TenantId, f.ItemId } into joined
            from f in joined.DefaultIfEmpty()
            where f == null || f.NextAttemptAt <= at
            orderby f == null ? 0 : 1,
                o.Payments.Where(p => p.Outcome == PaymentOutcome.Unknown
                    || (p.Outcome == PaymentOutcome.Pending && p.AttemptedAt < staleBefore)).Min(p => p.AttemptedAt),
                o.Id
            select new JobItem(o.TenantId, o.Id))
            .Take(batchSize)
            .ToListAsync(cancellationToken);
    }

    private IQueryable<JobItemFailure> FailuresOf(string jobName) =>
        dbContext.JobItemFailures
            .IgnoreQueryFilters([TicketingDbContext.TenantFilter])
            .AsNoTracking()
            .Where(f => f.JobName == jobName);
}
