using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Events;
using Acme.Ticketing.Application.Venues;
using Acme.Ticketing.Domain.Events;

namespace Acme.Ticketing.Application.TicketTypes;

/// <summary>Ticket type use cases (US3). Every method takes and forwards a <see cref="CancellationToken"/>.</summary>
public interface ITicketTypeService
{
    Task<TicketTypeResponse> CreateAsync(CreateTicketTypeCommand command, CancellationToken cancellationToken);

    Task<TicketTypeResponse> GetAsync(Guid eventId, Guid id, CancellationToken cancellationToken);

    Task<PagedResult<TicketTypeResponse>> ListAsync(ListTicketTypesQuery query, CancellationToken cancellationToken);

    Task<TicketTypeResponse> UpdateAsync(UpdateTicketTypeCommand command, CancellationToken cancellationToken);

    Task DeleteAsync(Guid eventId, Guid id, CancellationToken cancellationToken);
}

/// <summary>
/// Ticket types are reached only through their event (FR-213): an event that is unknown, deleted or another
/// organizer's gives 404 for every operation, and so does a ticket type addressed through another event. Writes go
/// through the <see cref="Event"/> aggregate, which enforces every rule that spans the event's ticket types; the
/// event entry is never marked changed, so its version stays put (FR-213, research R39).
/// </summary>
public sealed class TicketTypeService(
    IEventRepository events,
    IVenueRepository venues,
    ITicketTypeRepository ticketTypes,
    IUnitOfWork unitOfWork,
    TimeProvider clock) : ITicketTypeService
{
    public const string TicketsOfferedMetaKey = "ticketsOffered";

    private const string EventResource = "event";

    private const string Resource = "ticket type";

    public async Task<TicketTypeResponse> CreateAsync(CreateTicketTypeCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        return await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                var owner = await LockAndLoadEventAsync(command.EventId, ct);
                var created = owner.AddTicketType(
                    command.Name,
                    command.Description,
                    command.Price,
                    command.Currency,
                    command.Quantity,
                    command.SalesStartsAt,
                    command.SalesEndsAt,
                    clock.GetUtcNow());
                await unitOfWork.SaveChangesAsync(ct);
                return created.ToResponse();
            },
            cancellationToken);
    }

    public async Task<TicketTypeResponse> GetAsync(Guid eventId, Guid id, CancellationToken cancellationToken)
    {
        await EnsureEventExistsAsync(eventId, cancellationToken);
        var ticketType = await ticketTypes.GetAsync(eventId, id, cancellationToken) ?? throw NotFoundException.For(Resource, id);
        return ticketType.ToResponse();
    }

    public async Task<PagedResult<TicketTypeResponse>> ListAsync(ListTicketTypesQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        await EnsureEventExistsAsync(query.EventId, cancellationToken);
        var (items, totalCount, ticketsOffered) = await ticketTypes.SearchAsync(query, cancellationToken);
        return new PagedResult<TicketTypeResponse>(
            [.. items.Select(t => t.ToResponse())],
            query.Page,
            query.PageSize,
            totalCount,
            new Dictionary<string, object> { [TicketsOfferedMetaKey] = ticketsOffered });
    }

    /// <summary>
    /// Locks and loads the event → ticket type not in the event → 404 → stale version → 409 (before any aggregate
    /// rule, so a stale edit of an ended event gets 409) → aggregate update → mark only this ticket type changed → save.
    /// </summary>
    public async Task<TicketTypeResponse> UpdateAsync(UpdateTicketTypeCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        return await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                var owner = await LockAndLoadEventAsync(command.EventId, ct);
                var existing = owner.TicketTypes.FirstOrDefault(t => t.Id == command.Id) ?? throw NotFoundException.For(Resource, command.Id);
                if (existing.Version != command.Version)
                {
                    throw ConflictException.ConcurrentChange(Resource);
                }

                var updated = owner.UpdateTicketType(
                    command.Id,
                    command.Name,
                    command.Description,
                    command.Price,
                    command.Currency,
                    command.Quantity,
                    command.SalesStartsAt,
                    command.SalesEndsAt,
                    clock.GetUtcNow()) ?? throw NotFoundException.For(Resource, command.Id);
                ticketTypes.MarkUpdated(updated);
                await unitOfWork.SaveChangesAsync(ct);
                return updated.ToResponse();
            },
            cancellationToken);
    }

    public Task DeleteAsync(Guid eventId, Guid id, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                var owner = await LockAndLoadEventAsync(eventId, ct);
                if (!owner.RemoveTicketType(id, clock.GetUtcNow()))
                {
                    throw NotFoundException.For(Resource, id);
                }

                await unitOfWork.SaveChangesAsync(ct);
            },
            cancellationToken);

    /// <summary>
    /// The write path's lock order (research R40): the event <c>FOR UPDATE</c> (unknown → 404), then the venue that
    /// locked row points at <c>FOR SHARE</c>, and only then the event with its venue and ticket types. Loading anything
    /// before every lock is held could keep a capacity read before a concurrent capacity decrease committed.
    /// </summary>
    private async Task<Event> LockAndLoadEventAsync(Guid eventId, CancellationToken cancellationToken)
    {
        var locked = await events.LockAsync(eventId, cancellationToken) ?? throw NotFoundException.For(EventResource, eventId);
        if (locked.VenueId is { } venueId)
        {
            await venues.LockAsync(venueId, exclusive: false, cancellationToken);
        }

        return await events.GetForChangeAsync(eventId, cancellationToken) ?? throw NotFoundException.For(EventResource, eventId);
    }

    private async Task EnsureEventExistsAsync(Guid eventId, CancellationToken cancellationToken)
    {
        if (!await events.ExistsAsync(eventId, cancellationToken))
        {
            throw NotFoundException.For(EventResource, eventId);
        }
    }
}
