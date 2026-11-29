using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Domain.Events;

namespace Acme.Ticketing.Application.Events;

/// <summary>Data access for <see cref="Event"/>, scoped to the current organizer.</summary>
public interface IEventRepository : IRepository<Event>;
