using Acme.Ticketing.Infrastructure.Persistence;
using Acme.Ticketing.Infrastructure.Persistence.Configurations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Acme.Ticketing.Infrastructure.Caching;

/// <summary>The <c>cache_epoch</c> row through a service scope of its own. <c>ExecuteUpdateAsync</c> runs no interceptor and needs no tenant (research R101).</summary>
public sealed class EfCacheEpochStore(IServiceScopeFactory scopes) : ICacheEpochStore
{
    public async Task<long> ReadAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
        return await ReadAsync(db, cancellationToken);
    }

    public async Task<long> RaiseAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
        await db.Set<CacheEpochRow>()
            .Where(row => row.Id == CacheEpochRow.SingleId)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Epoch, row => row.Epoch + 1), cancellationToken);
        return await ReadAsync(db, cancellationToken);
    }

    private static Task<long> ReadAsync(TicketingDbContext db, CancellationToken cancellationToken) =>
        db.Set<CacheEpochRow>().AsNoTracking().Where(row => row.Id == CacheEpochRow.SingleId).Select(row => row.Epoch).SingleAsync(cancellationToken);
}
