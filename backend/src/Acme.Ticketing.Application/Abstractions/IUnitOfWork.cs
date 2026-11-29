namespace Acme.Ticketing.Application.Abstractions;

/// <summary>
/// Commits pending changes in one transaction. A stale version or a database constraint violation
/// surfaces as <see cref="Common.ConflictException"/> (DAT-04, DAT-05).
/// </summary>
public interface IUnitOfWork
{
    Task<int> SaveChangesAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Forgets every pending change and loaded entity, so the next read sees the current data. Used to
    /// retry after a save lost a race (see <see cref="Common.ConflictException.IsConcurrentChange"/>).
    /// </summary>
    void DiscardChanges();
}
