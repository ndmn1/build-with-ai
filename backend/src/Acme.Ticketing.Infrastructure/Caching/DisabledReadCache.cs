using Acme.Ticketing.Application.Caching;

namespace Acme.Ticketing.Infrastructure.Caching;

/// <summary>
/// What <see cref="IReadCache"/> resolves to while the cache is off: nothing is kept and nothing is created. The decorators are not used
/// then (research R97), so this exists only to keep the service graph complete.
/// </summary>
public sealed class DisabledReadCache : IReadCache
{
    public ValueTask<CacheLookup> LookupAsync(CacheEntryKey key, CancellationToken cancellationToken) =>
        ValueTask.FromResult(CacheLookup.Unavailable(FallbackReason.Error));

    public ValueTask<bool> StoreAsync(CacheEntryKey key, string token, string payload, TimeSpan ttl, CancellationToken cancellationToken) =>
        ValueTask.FromResult(false);

    public ValueTask<InvalidationResult> InvalidateAsync(IReadOnlyCollection<CacheScope> scopes, CancellationToken cancellationToken) =>
        ValueTask.FromResult(InvalidationResult.Done);
}
