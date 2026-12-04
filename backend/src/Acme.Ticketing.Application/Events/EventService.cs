using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Orders;
using Acme.Ticketing.Application.Venues;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Events;
using Acme.Ticketing.Domain.Venues;

namespace Acme.Ticketing.Application.Events;

/// <summary>Event use cases (research R3). Every method takes and forwards a <see cref="CancellationToken"/>.</summary>
public interface IEventService
{
    Task<EventResponse> CreateAsync(CreateEventCommand command, CancellationToken cancellationToken);

    Task<EventResponse> GetAsync(Guid id, CancellationToken cancellationToken);

    Task<PagedResult<EventResponse>> ListAsync(ListEventsQuery query, CancellationToken cancellationToken);

    Task<EventResponse> UpdateAsync(UpdateEventCommand command, CancellationToken cancellationToken);

    Task DeleteAsync(Guid id, CancellationToken cancellationToken);
}

public sealed class EventService(
    IEventRepository events,
    IVenueRepository venues,
    IOrderRepository orders,
    IUnitOfWork unitOfWork,
    TimeProvider clock) : IEventService
{
    public const string VenueNotFoundMessage = "Venue not found.";

    /// <summary>The 409 detail when paid orders or payments in flight keep an event from being deleted (FR-321).</summary>
    public const string SoldTicketsMessage = "The event has sold tickets and can't be deleted.";

    private const string Resource = "event";

    /// <summary>How many times a delete is tried when concurrent writes keep winning the race.</summary>
    public const int MaxDeleteAttempts = 5;

    /// <summary>
    /// Without a venue: domain create → save (feature 001). With a venue, in one transaction: lock the venue (shared)
    /// → load it → domain create → save. A venue that isn't the caller's organizer's is reported exactly like an
    /// unknown one: 400 <c>venueId</c> "Venue not found." (US2-3, research R40, R44).
    /// </summary>
    public async Task<EventResponse> CreateAsync(CreateEventCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (command.VenueId is not { } venueId)
        {
            var created = Event.Create(command.Title, command.Description, command.StartsAt, command.EndsAt, venue: null, clock.GetUtcNow());
            events.Add(created);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return created.ToResponse();
        }

        return await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                var venue = await LockAndLoadVenueAsync(venueId, ct);
                var created = Event.Create(command.Title, command.Description, command.StartsAt, command.EndsAt, venue, clock.GetUtcNow());
                events.Add(created);
                await unitOfWork.SaveChangesAsync(ct);
                return created.ToResponse();
            },
            cancellationToken);
    }

    public async Task<EventResponse> GetAsync(Guid id, CancellationToken cancellationToken) =>
        (await FindAsync(id, cancellationToken)).ToResponse();

    public async Task<PagedResult<EventResponse>> ListAsync(ListEventsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var (items, totalCount) = await events.SearchAsync(query, cancellationToken);
        return new PagedResult<EventResponse>([.. items.Select(e => e.ToResponse())], query.Page, query.PageSize, totalCount);
    }

    /// <summary>
    /// In one transaction: lock the event → lock the new venue (shared), if any → load the event with its venue and
    /// ticket types → compare the version (mismatch → 409) → venue missing → 400 → domain update (FR-210, FR-217)
    /// → mark only the event modified → save. The locks come first, so a concurrent ticket type change or capacity
    /// decrease either finishes before this reads the state or waits for it (research R40). The caller's version is
    /// the concurrency token's original value, and the event is marked modified even when nothing changed, so every
    /// successful update increments the version (FR-027).
    /// </summary>
    public async Task<EventResponse> UpdateAsync(UpdateEventCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        return await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                if (await events.LockAsync(command.Id, forShare: false, ct) is null)
                {
                    throw NotFoundException.For(Resource, command.Id);
                }

                var venueLocked = command.VenueId is { } venueId && await venues.LockAsync(venueId, exclusive: false, ct);

                var existing = await events.GetForChangeAsync(command.Id, ct) ?? throw NotFoundException.For(Resource, command.Id);
                if (existing.Version != command.Version)
                {
                    throw ConflictException.ConcurrentChange(Resource);
                }

                Venue? venue = null;
                if (command.VenueId is { } newVenueId)
                {
                    venue = (venueLocked ? await venues.GetByIdAsync(newVenueId, ct) : null) ?? throw VenueNotFound();
                }

                existing.Update(command.Title, command.Description, command.StartsAt, command.EndsAt, venue, clock.GetUtcNow());
                events.Update(existing);
                events.SetOriginalVersion(existing, command.Version);
                await unitOfWork.SaveChangesAsync(ct);
                return existing.ToResponse();
            },
            cancellationToken);
    }

    /// <summary>
    /// Soft delete without a version (clarification Q3). Deleted and foreign events are hidden by the
    /// query filters, so they are not found; persistence records the deletion instead of removing the row.
    /// The save still runs the versioned UPDATE, so the version stays monotonic, but a delete must ignore
    /// concurrent changes (FR-028): when another writer commits between the load and the save, the
    /// pending change is discarded and the delete starts again from the current row. If that writer
    /// deleted the event, the reload finds nothing and the result is 404 (FR-014, US5/AC3). The event's ticket
    /// types are not loaded, so they stay with the deleted event and get no audit record (spec edge case).
    /// </summary>
    /// <remarks>
    /// Feature 004 (research R62): the whole delete runs in one transaction under the event's <c>FOR UPDATE</c> lock, which
    /// waits for purchases and payment starts (they take it <c>FOR SHARE</c>). An event with paid orders, or with a charge
    /// pending or unknown, is refused with 409; afterwards its orders awaiting payment can't be paid.
    /// </remarks>
    public Task DeleteAsync(Guid id, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                for (var attempt = 1; ; attempt++)
                {
                    if (await events.LockAsync(id, forShare: false, ct) is null)
                    {
                        throw NotFoundException.For(Resource, id);
                    }

                    if (await orders.CountBlockingEventDeleteAsync(id, ct) > 0)
                    {
                        throw new ConflictException(SoldTicketsMessage);
                    }

                    var existing = await FindAsync(id, ct);
                    events.Remove(existing);
                    try
                    {
                        await unitOfWork.SaveChangesAsync(ct);
                        return;
                    }
                    catch (ConflictException conflict) when (conflict.IsConcurrentChange && attempt < MaxDeleteAttempts)
                    {
                        unitOfWork.DiscardChanges();
                    }
                }
            },
            cancellationToken);

    private async Task<Venue> LockAndLoadVenueAsync(Guid venueId, CancellationToken cancellationToken)
    {
        if (!await venues.LockAsync(venueId, exclusive: false, cancellationToken))
        {
            throw VenueNotFound();
        }

        return await venues.GetByIdAsync(venueId, cancellationToken) ?? throw VenueNotFound();
    }

    private static DomainValidationException VenueNotFound() => new(Event.Fields.VenueId, VenueNotFoundMessage);

    private async Task<Event> FindAsync(Guid id, CancellationToken cancellationToken) =>
        await events.GetByIdAsync(id, cancellationToken) ?? throw NotFoundException.For(Resource, id);
}
