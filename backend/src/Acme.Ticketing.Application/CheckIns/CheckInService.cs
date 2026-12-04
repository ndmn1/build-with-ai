using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Domain.CheckIns;
using Acme.Ticketing.Domain.Orders;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Application.CheckIns;

/// <summary>The write side of check-in: admit a scanned ticket at an event's door.</summary>
public interface ICheckInService
{
    /// <summary>
    /// Admits the ticket with <paramref name="ticketCode"/> to event <paramref name="eventId"/>, or refuses with a
    /// <see cref="CheckInRefusedException"/> (nothing recorded) or <see cref="NotFoundException"/> for an unknown event.
    /// </summary>
    Task<CheckInResponse> AdmitAsync(Guid eventId, string? ticketCode, string? gate, CancellationToken cancellationToken);
}

/// <summary>
/// Checks a ticket in (plan.md "Write path", feature 006 research R83, R85, R86): one ordered method. Steps 1 to 4 (code, ticket,
/// event and its period, the ticket's event) run before the lock, so a refusal that doesn't need it never takes it. Step 5 is
/// the only lock: the ticket row <c>FOR UPDATE</c>, then the check-in lookup, the void check and the insert in one
/// transaction, so parallel scans of one ticket admit exactly once and different tickets never wait for each other. A refusal
/// writes nothing and no audit record, and is logged with the masked code prefix only. The check-in time and the period use
/// the service's clock, never a client value. This is the only place a future <c>ICheckInNotifier</c> would be called (INT-07).
/// </summary>
public sealed class CheckInService(
    ICheckInRepository checkIns,
    IUnitOfWork unitOfWork,
    ICurrentUser currentUser,
    IOptions<CheckInOptions> options,
    ICheckInEvents events,
    CheckInTelemetry telemetry,
    TimeProvider clock) : ICheckInService
{
    /// <summary>The 409 detail when the unique index refuses a second check-in of one ticket (the lock normally makes this unreachable).</summary>
    public const string AlreadyCheckedInDetail = "This ticket has already been checked in.";

    private const string EventResource = "event";

    public async Task<CheckInResponse> AdmitAsync(Guid eventId, string? ticketCode, string? gate, CancellationToken cancellationToken)
    {
        try
        {
            var response = await AdmitCoreAsync(eventId, ticketCode, gate, cancellationToken);
            telemetry.RecordAdmitted();
            return response;
        }
        catch (CheckInRefusedException refused)
        {
            telemetry.RecordRefused(refused.Reason);
            events.Refused(refused.Reason, eventId, TicketCodeFormat.Mask(ticketCode));
            throw;
        }
    }

    private async Task<CheckInResponse> AdmitCoreAsync(Guid eventId, string? ticketCode, string? gate, CancellationToken cancellationToken)
    {
        // 1. A malformed code is "not recognized" without a query.
        if (!TicketCodeFormat.TryNormalize(ticketCode, out var code))
        {
            throw CheckInRefusedException.CodeNotRecognized();
        }

        // 2. The ticket, through the tenant filter: another organizer's code is unknown.
        var ticket = await checkIns.FindTicketByCodeAsync(code, cancellationToken)
            ?? throw CheckInRefusedException.CodeNotRecognized();

        // 3. The event, deleted ones included: unknown or another organizer's is 404; deleted or outside the period is "not open".
        var now = clock.GetUtcNow();
        var checkInEvent = await checkIns.FindEventAsync(eventId, cancellationToken)
            ?? throw NotFoundException.For(EventResource, eventId);
        if (checkInEvent.IsDeleted)
        {
            throw CheckInRefusedException.EventDeletedRefusal(eventId);
        }

        var opensAt = checkInEvent.StartsAt.AddMinutes(-options.Value.OpenBeforeStartMinutes);
        var closesAt = checkInEvent.EndsAt.AddMinutes(options.Value.CloseAfterEndMinutes);
        if (now < opensAt || now > closesAt)
        {
            throw CheckInRefusedException.NotOpen(eventId, opensAt, closesAt);
        }

        // 4. A ticket for another event of the organizer names that event.
        if (ticket.EventId != eventId)
        {
            var other = await checkIns.FindEventAsync(ticket.EventId, cancellationToken);
            throw CheckInRefusedException.WrongEvent(ticket.EventId, other?.Title ?? string.Empty);
        }

        // 5. The only lock. A parallel scan of this ticket waits here and then sees the committed check-in.
        return await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                if (!await checkIns.LockTicketAsync(ticket.TicketId, ct))
                {
                    throw CheckInRefusedException.CodeNotRecognized();
                }

                if (await checkIns.FindForTicketAsync(ticket.TicketId, ct) is { } first)
                {
                    throw CheckInRefusedException.AlreadyCheckedIn(first.CheckedInAt, first.Gate, first.StaffName);
                }

                // Read after the lock: a refund that committed meanwhile is seen, and a refund after this commit leaves the check-in.
                if (await checkIns.GetTicketStatusAsync(ticket.TicketId, ct) is not TicketStatus.Valid)
                {
                    throw CheckInRefusedException.TicketVoid();
                }

                var checkIn = CheckIn.Record(
                    eventId,
                    ticket.TicketId,
                    ticket.TicketTypeId,
                    ticket.TicketTypeName,
                    now,
                    gate,
                    currentUser.UserId,
                    currentUser.DisplayName);
                checkIns.Add(checkIn);
                await unitOfWork.SaveChangesAsync(ct);
                return checkIn.ToResponse(checkInEvent.Title);
            },
            cancellationToken);
    }
}
