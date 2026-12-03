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

    /// <summary>
    /// Runs <paramref name="work"/> in one database transaction (read committed) and commits when it completes; any
    /// exception rolls everything back, audit records included. Row locks taken inside are held until the commit,
    /// which is how capacity-relevant writes are serialized (research R40). Inside an existing transaction it just
    /// runs <paramref name="work"/>.
    /// </summary>
    Task ExecuteInTransactionAsync(Func<CancellationToken, Task> work, CancellationToken cancellationToken);

    /// <inheritdoc cref="ExecuteInTransactionAsync(Func{CancellationToken, Task}, CancellationToken)"/>
    Task<T> ExecuteInTransactionAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken);
}
