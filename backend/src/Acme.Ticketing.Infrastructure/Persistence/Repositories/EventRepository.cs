using Acme.Ticketing.Application.Events;
using Acme.Ticketing.Domain.Events;

namespace Acme.Ticketing.Infrastructure.Persistence.Repositories;

public sealed class EventRepository(TicketingDbContext dbContext) : Repository<Event>(dbContext), IEventRepository;
