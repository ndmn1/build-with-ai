using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Domain.Common;

namespace Acme.Ticketing.Application.Abstractions;

/// <summary>
/// Generic data access for one entity type (DAT-01). Every read is tenant-scoped and hides
/// soft-deleted rows; writes are committed by <see cref="IUnitOfWork"/>.
/// </summary>
public interface IRepository<T>
    where T : Entity
{
    Task<T?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    Task<PagedResult<T>> ListAsync(PageRequest page, CancellationToken cancellationToken);

    Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken);

    void Add(T entity);

    void Update(T entity);

    void Remove(T entity);

    /// <summary>
    /// Sets the version the caller last saw as the concurrency token's original value, so the save
    /// fails with a conflict if someone else changed the row in the meantime (research R7).
    /// </summary>
    void SetOriginalVersion(T entity, long version);
}
