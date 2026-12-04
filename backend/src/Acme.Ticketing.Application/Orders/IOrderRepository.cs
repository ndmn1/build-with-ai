using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Domain.Orders;

namespace Acme.Ticketing.Application.Orders;

/// <summary>
/// Data access for <see cref="Order"/>, scoped to the current organizer (data-model.md "Abstractions"). Attendee operations
/// pass the attendee ID, so another attendee's order is not found. Only the row lock is raw SQL; every count, list and
/// lookup goes through the named <c>Tenant</c> and soft-delete query filters (plan.md Complexity Tracking).
/// </summary>
public interface IOrderRepository : IRepository<Order>
{
    /// <summary>
    /// Locks order <paramref name="orderId"/> of the current organizer (and of <paramref name="attendeeId"/> when given)
    /// for change until the transaction ends. False, and nothing locked, when there is no such order. Must run inside
    /// <see cref="IUnitOfWork.ExecuteInTransactionAsync(Func{CancellationToken, Task}, CancellationToken)"/>, after the event
    /// lock when one is taken (lock order: event → venue → ticket types → order).
    /// </summary>
    Task<bool> LockAsync(Guid orderId, string? attendeeId, CancellationToken cancellationToken);

    /// <summary>The order with its lines, payments and tickets, tracked for change. Call it after the lock.</summary>
    Task<Order?> GetForChangeAsync(Guid orderId, CancellationToken cancellationToken);

    /// <summary>The order with its lines, payments and tickets and its event's title, untracked; for responses.</summary>
    Task<OrderDetail?> GetDetailAsync(Guid orderId, string? attendeeId, CancellationToken cancellationToken);

    /// <summary>
    /// The ID of the attendee's order placed with <paramref name="requestKey"/> after <paramref name="placedAfter"/>
    /// (now − <c>Idempotency:RetentionHours</c>; the seeder passes <see cref="DateTimeOffset.MinValue"/>), if any (research R57).
    /// </summary>
    Task<Guid?> FindByRequestKeyAsync(string attendeeId, string requestKey, DateTimeOffset placedAfter, CancellationToken cancellationToken);

    /// <summary>
    /// Sold and held admissions of <paramref name="ticketTypeIds"/> at <paramref name="now"/>, in one grouped query
    /// (research R55). A ticket type without orders has 0 and 0.
    /// </summary>
    Task<TicketCounts> GetTicketCountsAsync(IReadOnlyCollection<Guid> ticketTypeIds, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>One page of the attendee's orders, newest first (research R63).</summary>
    Task<(IReadOnlyList<OrderSummary> Items, int TotalCount)> SearchMineAsync(ListMyOrdersQuery query, CancellationToken cancellationToken);

    /// <summary>One filtered, sorted page of the organizer's orders (research R63).</summary>
    Task<(IReadOnlyList<OrderSummary> Items, int TotalCount)> SearchAsync(ListOrdersQuery query, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>
    /// How many orders of event <paramref name="eventId"/> keep it from being deleted: paid ones, and ones with a charge
    /// pending or unknown (research R62).
    /// </summary>
    Task<int> CountBlockingEventDeleteAsync(Guid eventId, CancellationToken cancellationToken);
}

/// <summary>An order with its event's title (kept after the event is deleted).</summary>
public sealed record OrderDetail(Order Order, string EventTitle);

/// <summary>The fields of a list item, read without lines, payments or tickets.</summary>
public sealed record OrderSummary(
    Guid Id,
    Guid EventId,
    string EventTitle,
    OrderStatus Status,
    DateTimeOffset? HoldExpiresAt,
    DateTimeOffset? PaymentGraceEndsAt,
    string Currency,
    decimal Total,
    int TicketCount,
    DateTimeOffset PlacedAt,
    string BuyerName,
    string BuyerEmail);
