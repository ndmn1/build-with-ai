using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Domain.Venues;

namespace Acme.Ticketing.Application.Venues;

/// <summary>Data access for <see cref="Venue"/>, scoped to the current organizer.</summary>
public interface IVenueRepository : IRepository<Venue>
{
    /// <summary>
    /// Locks the current organizer's venue <paramref name="id"/> until the transaction ends: exclusively for a
    /// capacity change or a delete, shared for a change that relies on its capacity (research R40). Returns false,
    /// and locks nothing, when the organizer has no such venue. Must run inside
    /// <see cref="IUnitOfWork.ExecuteInTransactionAsync(Func{CancellationToken, Task}, CancellationToken)"/>.
    /// </summary>
    Task<bool> LockAsync(Guid id, bool exclusive, CancellationToken cancellationToken);

    /// <summary>True when another venue of the organizer (not <paramref name="exceptId"/>) has this name, ignoring case.</summary>
    Task<bool> NameExistsAsync(string name, Guid? exceptId, CancellationToken cancellationToken);

    /// <summary>One filtered, sorted page of venues plus the total number of matches.</summary>
    Task<(IReadOnlyList<Venue> Items, int TotalCount)> SearchAsync(ListVenuesQuery query, CancellationToken cancellationToken);
}
