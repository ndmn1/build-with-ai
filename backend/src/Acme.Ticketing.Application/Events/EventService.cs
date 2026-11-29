using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Domain.Events;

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

public sealed class EventService(IEventRepository events, IUnitOfWork unitOfWork, TimeProvider clock) : IEventService
{
    private const string Resource = "event";

    /// <summary>How many times a delete is tried when concurrent writes keep winning the race.</summary>
    public const int MaxDeleteAttempts = 5;

    public async Task<EventResponse> CreateAsync(CreateEventCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var created = Event.Create(command.Title, command.Description, command.StartsAt, command.EndsAt, clock.GetUtcNow());
        events.Add(created);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return created.ToResponse();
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
    /// Load → compare the version (mismatch → conflict) → domain update → mark modified → use the caller's
    /// version as the concurrency token's original value → save. A concurrent writer that saved first makes
    /// the save fail, which the unit of work turns into a conflict too (research R7, DAT-04). The entity is
    /// marked modified even when the submitted values equal the stored ones, so every successful update
    /// increments the version, refreshes the update stamp and runs the versioned UPDATE (FR-027).
    /// </summary>
    public async Task<EventResponse> UpdateAsync(UpdateEventCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var existing = await FindAsync(command.Id, cancellationToken);
        if (existing.Version != command.Version)
        {
            throw ConflictException.ConcurrentChange(Resource);
        }

        existing.Update(command.Title, command.Description, command.StartsAt, command.EndsAt, clock.GetUtcNow());
        events.Update(existing);
        events.SetOriginalVersion(existing, command.Version);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return existing.ToResponse();
    }

    /// <summary>
    /// Soft delete without a version (clarification Q3). Deleted and foreign events are hidden by the
    /// query filters, so they are not found; persistence records the deletion instead of removing the row.
    /// The save still runs the versioned UPDATE, so the version stays monotonic, but a delete must ignore
    /// concurrent changes (FR-028): when another writer commits between the load and the save, the
    /// pending change is discarded and the delete starts again from the current row. If that writer
    /// deleted the event, the reload finds nothing and the result is 404 (FR-014, US5/AC3).
    /// </summary>
    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            var existing = await FindAsync(id, cancellationToken);
            events.Remove(existing);
            try
            {
                await unitOfWork.SaveChangesAsync(cancellationToken);
                return;
            }
            catch (ConflictException conflict) when (conflict.IsConcurrentChange && attempt < MaxDeleteAttempts)
            {
                unitOfWork.DiscardChanges();
            }
        }
    }

    private async Task<Event> FindAsync(Guid id, CancellationToken cancellationToken) =>
        await events.GetByIdAsync(id, cancellationToken) ?? throw NotFoundException.For(Resource, id);
}
