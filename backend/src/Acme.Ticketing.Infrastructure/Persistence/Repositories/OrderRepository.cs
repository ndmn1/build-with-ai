using System.Linq.Expressions;
using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Orders;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Events;
using Acme.Ticketing.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace Acme.Ticketing.Infrastructure.Persistence.Repositories;

/// <summary>
/// EF Core access to orders (research R55, R63). Only <see cref="LockAsync"/> is raw SQL, and it names the tenant, the
/// soft-delete rule and, for attendee operations, the attendee itself (plan.md Complexity Tracking). Counts, lists and the
/// delete check are LINQ through the named <c>Tenant</c> and soft-delete query filters. The effective-status rule is one
/// shared expression with <c>now</c> as a parameter, the SQL twin of <see cref="Order.EffectiveStatus"/>.
/// </summary>
public sealed class OrderRepository(TicketingDbContext dbContext, ITenantContext tenantContext)
    : Repository<Order>(dbContext), IOrderRepository
{
    public async Task<bool> LockAsync(Guid orderId, string? attendeeId, CancellationToken cancellationToken)
    {
        RowLocks.EnsureInTransaction(DbContext);
        var tenantId = tenantContext.TenantId;

        var query = attendeeId is null
            ? DbContext.Database.SqlQuery<int>(
                $"""
                SELECT 1 AS "Value" FROM orders
                WHERE id = {orderId} AND tenant_id = {tenantId} AND is_deleted = false
                FOR UPDATE
                """)
            : DbContext.Database.SqlQuery<int>(
                $"""
                SELECT 1 AS "Value" FROM orders
                WHERE id = {orderId} AND tenant_id = {tenantId} AND is_deleted = false AND attendee_id = {attendeeId}
                FOR UPDATE
                """);

        return (await query.ToListAsync(cancellationToken)).Count > 0;
    }

    public Task<Order?> GetForChangeAsync(Guid orderId, CancellationToken cancellationToken) =>
        WithParts(Set).FirstOrDefaultAsync(o => o.Id == orderId, cancellationToken);

    public async Task<OrderDetail?> GetDetailAsync(Guid orderId, string? attendeeId, CancellationToken cancellationToken)
    {
        var order = await WithParts(Set.AsNoTracking())
            .FirstOrDefaultAsync(o => o.Id == orderId && (attendeeId == null || o.AttendeeId == attendeeId), cancellationToken);
        if (order is null)
        {
            return null;
        }

        var titles = await EventTitlesAsync([order.EventId], cancellationToken);
        return new OrderDetail(order, titles.GetValueOrDefault(order.EventId, string.Empty));
    }

    public Task<Guid?> FindByRequestKeyAsync(string attendeeId, string requestKey, DateTimeOffset placedAfter, CancellationToken cancellationToken)
    {
        var after = placedAfter == DateTimeOffset.MinValue ? placedAfter : placedAfter.ToUniversalTime();
        return Set.AsNoTracking()
            .Where(o => o.AttendeeId == attendeeId && o.RequestKey == requestKey && o.PlacedAt > after)
            .OrderByDescending(o => o.PlacedAt)
            .Select(o => (Guid?)o.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>One grouped query over the orders that sell or hold tickets at <paramref name="now"/> (research R55).</summary>
    public async Task<TicketCounts> GetTicketCountsAsync(IReadOnlyCollection<Guid> ticketTypeIds, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ticketTypeIds);
        if (ticketTypeIds.Count == 0)
        {
            return TicketCounts.None;
        }

        var at = now.ToUniversalTime();
        var ids = ticketTypeIds.Select(id => (Guid?)id).ToList();
        var rows = await Set.AsNoTracking()
            .Where(SellsOrHolds(at))
            .SelectMany(
                o => o.Lines.Where(l => ids.Contains(l.TicketTypeId)),
                (o, l) => new { l.TicketTypeId, Paid = o.Status == OrderStatus.Paid, l.Quantity })
            .GroupBy(x => x.TicketTypeId)
            .Select(g => new
            {
                Id = g.Key,
                Sold = g.Sum(x => x.Paid ? x.Quantity : 0),
                Held = g.Sum(x => x.Paid ? 0 : x.Quantity),
            })
            .ToListAsync(cancellationToken);

        return new TicketCounts(rows.Where(r => r.Id != null).ToDictionary(r => r.Id!.Value, r => (r.Sold, r.Held)));
    }

    public async Task<(IReadOnlyList<OrderSummary> Items, int TotalCount)> SearchMineAsync(ListMyOrdersQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var orders = Set.AsNoTracking().Where(o => o.AttendeeId == query.AttendeeId);

        var total = await orders.CountAsync(cancellationToken);
        if (new PageRequest(query.Page, query.PageSize).SkipWithin(total) is not { } skip)
        {
            return ([], total);
        }

        var page = await orders
            .OrderByDescending(o => o.PlacedAt)
            .ThenByDescending(o => o.Id)
            .Skip(skip)
            .Take(query.PageSize)
            .Select(SummaryRow)
            .ToListAsync(cancellationToken);
        return (await WithTitlesAsync(page, cancellationToken), total);
    }

    /// <summary>
    /// Filters: event, ticket type (<c>EXISTS</c> over lines), effective status at <paramref name="now"/>, buyer email against
    /// the lower-cased column, and the half-open placed range. The sort is tie-broken by ID in the same direction (R63).
    /// </summary>
    public async Task<(IReadOnlyList<OrderSummary> Items, int TotalCount)> SearchAsync(ListOrdersQuery query, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var at = now.ToUniversalTime();
        var orders = Set.AsNoTracking();

        if (query.EventId is { } eventId)
        {
            orders = orders.Where(o => o.EventId == eventId);
        }

        if (query.TicketTypeId is { } ticketTypeId)
        {
            orders = orders.Where(o => o.Lines.Any(l => l.TicketTypeId == ticketTypeId));
        }

        if (query.Status is { } status)
        {
            orders = orders.Where(HasEffectiveStatus(status, at));
        }

        if (!string.IsNullOrWhiteSpace(query.BuyerEmail))
        {
            var email = query.BuyerEmail.Trim().ToLowerInvariant();
            orders = orders.Where(o => o.BuyerEmailNormalized == email);
        }

        if (query.PlacedFrom is { } from)
        {
            var fromUtc = Entity.UtcMicroseconds(from);
            orders = orders.Where(o => o.PlacedAt >= fromUtc);
        }

        if (query.PlacedTo is { } to)
        {
            var toUtc = Entity.UtcMicroseconds(to);
            orders = orders.Where(o => o.PlacedAt < toUtc);
        }

        var total = await orders.CountAsync(cancellationToken);
        if (new PageRequest(query.Page, query.PageSize).SkipWithin(total) is not { } skip)
        {
            return ([], total);
        }

        var ordered = (query.SortField, query.SortDescending) switch
        {
            (OrderSortField.Total, false) => orders.OrderBy(o => o.Total).ThenBy(o => o.Id),
            (OrderSortField.Total, true) => orders.OrderByDescending(o => o.Total).ThenByDescending(o => o.Id),
            (OrderSortField.PlacedAt, false) => orders.OrderBy(o => o.PlacedAt).ThenBy(o => o.Id),
            _ => orders.OrderByDescending(o => o.PlacedAt).ThenByDescending(o => o.Id),
        };

        var page = await ordered.Skip(skip).Take(query.PageSize).Select(SummaryRow).ToListAsync(cancellationToken);
        return (await WithTitlesAsync(page, cancellationToken), total);
    }

    public Task<int> CountBlockingEventDeleteAsync(Guid eventId, CancellationToken cancellationToken) =>
        Set.CountAsync(
            o => o.EventId == eventId
                && (o.Status == OrderStatus.Paid
                    || o.Payments.Any(p => p.Kind == PaymentKind.Charge && (p.Outcome == PaymentOutcome.Pending || p.Outcome == PaymentOutcome.Unknown))),
            cancellationToken);

    /// <summary>Paid, or awaiting payment with the hold or the grace period still running at <paramref name="now"/>.</summary>
    private static Expression<Func<Order, bool>> SellsOrHolds(DateTimeOffset now) =>
        o => o.Status == OrderStatus.Paid
            || (o.Status == OrderStatus.AwaitingPayment && (o.HoldExpiresAt > now || o.PaymentGraceEndsAt > now));

    /// <summary>The effective status rule (data-model.md "Effective status") as SQL.</summary>
    private static Expression<Func<Order, bool>> HasEffectiveStatus(OrderStatus status, DateTimeOffset now) => status switch
    {
        OrderStatus.AwaitingPayment => o => o.Status == OrderStatus.AwaitingPayment && (o.HoldExpiresAt > now || o.PaymentGraceEndsAt > now),
        OrderStatus.Expired => o => o.Status == OrderStatus.Expired
            || (o.Status == OrderStatus.AwaitingPayment && o.HoldExpiresAt <= now && (o.PaymentGraceEndsAt == null || o.PaymentGraceEndsAt <= now)),
        _ => o => o.Status == status,
    };

    private static readonly Expression<Func<Order, OrderSummary>> SummaryRow = o => new OrderSummary(
        o.Id,
        o.EventId,
        string.Empty,
        o.Status,
        o.HoldExpiresAt,
        o.PaymentGraceEndsAt,
        o.Currency,
        o.Total,
        o.TicketCount,
        o.PlacedAt,
        o.BuyerName,
        o.BuyerEmail);

    private static IQueryable<Order> WithParts(IQueryable<Order> orders) =>
        orders.Include(o => o.Lines).Include(o => o.Payments).Include(o => o.Tickets).AsSplitQuery();

    private async Task<List<OrderSummary>> WithTitlesAsync(List<OrderSummary> page, CancellationToken cancellationToken)
    {
        var titles = await EventTitlesAsync([.. page.Select(s => s.EventId).Distinct()], cancellationToken);
        return [.. page.Select(s => s with { EventTitle = titles.GetValueOrDefault(s.EventId, string.Empty) })];
    }

    /// <summary>The titles of the current organizer's events, deleted ones included: an order keeps showing its event.</summary>
    private Task<Dictionary<Guid, string>> EventTitlesAsync(List<Guid> eventIds, CancellationToken cancellationToken) =>
        DbContext.Set<Event>()
            .IgnoreQueryFilters([TicketingDbContext.SoftDeleteFilter])
            .AsNoTracking()
            .Where(e => eventIds.Contains(e.Id))
            .ToDictionaryAsync(e => e.Id, e => e.Title, cancellationToken);
}
