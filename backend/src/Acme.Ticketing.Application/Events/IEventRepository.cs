using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Domain.Events;

namespace Acme.Ticketing.Application.Events;

/// <summary>Data access for <see cref="Event"/>, scoped to the current organizer.</summary>
public interface IEventRepository : IRepository<Event>
{
    /// <summary>One filtered, sorted page of events plus the total number of matches.</summary>
    Task<(IReadOnlyList<Event> Items, int TotalCount)> SearchAsync(ListEventsQuery query, CancellationToken cancellationToken);
}
