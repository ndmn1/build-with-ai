using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Domain.CheckIns;
using Acme.Ticketing.Domain.Orders;

namespace Acme.Ticketing.Application.CheckIns;

/// <summary>
/// Data access for <see cref="CheckIn"/>, scoped to the current organizer (data-model.md, feature 006 research R83, R88, R89).
/// Only <see cref="LockTicketAsync"/> is raw SQL, and it names the tenant (plan.md Complexity Tracking); every other read
/// goes through the named <c>Tenant</c> query filter, so another organizer's ticket, event or check-in is simply not found.
/// </summary>
public interface ICheckInRepository : IRepository<CheckIn>
{
    /// <summary>The ticket with <paramref name="code"/> (already normalized) with its type and event, or null. Untracked.</summary>
    Task<TicketForCheckIn?> FindTicketByCodeAsync(string code, CancellationToken cancellationToken);

    /// <summary>The current organizer's event, deleted ones included, or null for an unknown or another organizer's event.</summary>
    Task<CheckInEvent?> FindEventAsync(Guid eventId, CancellationToken cancellationToken);

    /// <summary>
    /// Locks ticket <paramref name="ticketId"/> of the current organizer <c>FOR UPDATE</c> until the transaction ends. False,
    /// and nothing locked, when there is no such ticket. Must run inside
    /// <see cref="IUnitOfWork.ExecuteInTransactionAsync(Func{CancellationToken, Task}, CancellationToken)"/>. Takes no order lock,
    /// so it can't deadlock with a refund (research R83).
    /// </summary>
    Task<bool> LockTicketAsync(Guid ticketId, CancellationToken cancellationToken);

    /// <summary>The stored status of the ticket as of now (read after the lock, so a refund that committed is seen).</summary>
    Task<TicketStatus?> GetTicketStatusAsync(Guid ticketId, CancellationToken cancellationToken);

    /// <summary>The check-in of the ticket, or null. Untracked.</summary>
    Task<CheckIn?> FindForTicketAsync(Guid ticketId, CancellationToken cancellationToken);

    /// <summary>
    /// Up to <c>PageSize + 1</c> check-ins of the event after the cursor position, newest first with ties broken by ID, using
    /// <c>ix_check_ins_tenant_id_event_id_checked_in_at_id</c>.
    /// </summary>
    Task<IReadOnlyList<CheckInListItemResponse>> SearchAsync(ListCheckInsQuery query, CancellationToken cancellationToken);

    /// <summary>
    /// The attendance counts of the event by ticket type, from one grouped statement, so the numbers agree with each other
    /// (research R89). Every ticket type of the event appears, with zeros if it has no tickets. The seam for a cached
    /// decorator in Phase 2.
    /// </summary>
    Task<IReadOnlyList<AttendanceRow>> GetAttendanceAsync(Guid eventId, CancellationToken cancellationToken);

    /// <summary>The ticket with <paramref name="code"/> with its event, state and first check-in, or null. Changes nothing.</summary>
    Task<TicketLookupRow?> LookupAsync(string code, CancellationToken cancellationToken);
}
