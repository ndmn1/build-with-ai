using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Domain.Events;

namespace Acme.Ticketing.Application.Events;

/// <summary>Event use cases (research R3). Every method takes and forwards a <see cref="CancellationToken"/>.</summary>
public interface IEventService
{
    Task<EventResponse> CreateAsync(CreateEventCommand command, CancellationToken cancellationToken);

    Task<EventResponse> GetAsync(Guid id, CancellationToken cancellationToken);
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

    private async Task<Event> FindAsync(Guid id, CancellationToken cancellationToken) =>
        await events.GetByIdAsync(id, cancellationToken) ?? throw NotFoundException.For(Resource, id);
}
