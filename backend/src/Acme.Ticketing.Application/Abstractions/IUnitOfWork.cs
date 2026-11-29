namespace Acme.Ticketing.Application.Abstractions;

/// <summary>
/// Commits pending changes in one transaction. A stale version or a database constraint violation
/// surfaces as <see cref="Common.ConflictException"/> (DAT-04, DAT-05).
/// </summary>
public interface IUnitOfWork
{
    Task<int> SaveChangesAsync(CancellationToken cancellationToken);
}
