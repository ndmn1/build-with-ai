using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace Acme.Ticketing.Infrastructure.Persistence.Repositories;

/// <summary>
/// EF Core implementation of <see cref="IRepository{T}"/>. Reads go through the context's named query
/// filters, so they only see the current tenant's rows that are not soft-deleted.
/// </summary>
public class Repository<T>(TicketingDbContext dbContext) : IRepository<T>
    where T : Entity
{
    protected TicketingDbContext DbContext { get; } = dbContext;

    protected DbSet<T> Set => DbContext.Set<T>();

    public virtual Task<T?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        Set.FirstOrDefaultAsync(e => e.Id == id, cancellationToken);

    public async Task<PagedResult<T>> ListAsync(PageRequest page, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(page);
        var query = Set.AsNoTracking();
        var total = await query.CountAsync(cancellationToken);
        List<T> items = page.SkipWithin(total) is { } skip
            ? await query.OrderBy(e => e.Id).Skip(skip).Take(page.PageSize).ToListAsync(cancellationToken)
            : [];
        return new PagedResult<T>(items, page.Page, page.PageSize, total);
    }

    public Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken) =>
        Set.AnyAsync(e => e.Id == id, cancellationToken);

    public void Add(T entity) => Set.Add(entity);

    public virtual void Update(T entity) => Set.Update(entity);

    public void Remove(T entity) => Set.Remove(entity);

    public void SetOriginalVersion(T entity, long version) =>
        DbContext.Entry(entity).Property(e => e.Version).OriginalValue = version;
}
