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
}

public sealed class EventService(IEventRepository events, IUnitOfWork unitOfWork, TimeProvider clock) : IEventService
{
    private const string Resource = "event";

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

    private async Task<Event> FindAsync(Guid id, CancellationToken cancellationToken) =>
        await events.GetByIdAsync(id, cancellationToken) ?? throw NotFoundException.For(Resource, id);
}
