using System.Globalization;
using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Caching;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Acme.Ticketing.Infrastructure.Caching;

/// <summary>
/// <see cref="IReadCache"/> over StackExchange.Redis (research R99–R101, R103). Lookup is one <c>MGET</c> of the scope key and the entry
/// key, a store is one compare-and-store script, an invalidation is a <c>SET</c> per scope. Every call goes through <see cref="CacheGuard"/>
/// and uses the database epoch in the scope key name. A token starts with its epoch (<c>{epoch}.{random}</c>), so an answer read in one
/// epoch can never be stored in the next. The payload is opaque: it is never read, logged or put in a tag.
/// </summary>
public sealed class RedisReadCache(
    RedisConnection connection,
    CacheGuard guard,
    ICacheEpoch epoch,
    LogRateLimiter limiter,
    ILogger<RedisReadCache> logger,
    IServiceProvider services) : IReadCache
{
    private string? CorrelationId => services.GetService(typeof(ICorrelationContext)) is ICorrelationContext correlation ? correlation.CorrelationId : null;

    public async ValueTask<CacheLookup> LookupAsync(CacheEntryKey key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        var result = await guard.RunAsync(
            async () =>
            {
                if (await epoch.CurrentAsync(cancellationToken) is not { } current)
                {
                    return CacheLookup.Unavailable(FallbackReason.EpochPending);
                }

                var database = connection.Database;
                var scopeKey = key.Scope.Key(current);
                var values = await database.StringGetAsync([scopeKey, key.Key]);
                var scopeToken = values[0].IsNull ? null : (string?)values[0];
                if (scopeToken is null)
                {
                    // A missing scope gets its token now (only if still missing), so concurrent readers share it and the
                    // single-flight of CachedReader can work. A write that replaces it later makes this reader's store fail.
                    var created = NewToken(current);
                    if (await database.StringSetAsync(scopeKey, created, RedisScripts.ScopeIdleExpiry, When.NotExists))
                    {
                        return CacheLookup.Miss(created);
                    }

                    return CacheLookup.Miss((string?)await database.StringGetAsync(scopeKey) ?? created);
                }

                if (values[1].IsNull)
                {
                    return CacheLookup.Miss(scopeToken);
                }

                var stored = (string)values[1]!;
                var separator = stored.IndexOf('|', StringComparison.Ordinal);
                if (separator < 0)
                {
                    return CacheLookup.Hit(scopeToken, stored);
                }

                return string.Equals(stored[..separator], scopeToken, StringComparison.Ordinal)
                    ? CacheLookup.Hit(scopeToken, stored[(separator + 1)..])
                    : CacheLookup.Miss(scopeToken);
            },
            CorrelationId,
            cancellationToken);
        return result.Succeeded ? result.Value! : CacheLookup.Unavailable(result.Reason);
    }

    public async ValueTask<bool> StoreAsync(CacheEntryKey key, string token, string payload, TimeSpan ttl, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(payload);
        if (ttl <= TimeSpan.Zero || string.IsNullOrEmpty(token))
        {
            return false;
        }

        var result = await guard.RunAsync(
            async () =>
            {
                if (await epoch.CurrentAsync(cancellationToken) is not { } current
                    || !token.StartsWith(current.ToString(CultureInfo.InvariantCulture) + ".", StringComparison.Ordinal))
                {
                    return false;
                }

                var reply = await connection.Database.ScriptEvaluateAsync(
                    RedisScripts.CompareAndStore,
                    [key.Scope.Key(current), key.Key],
                    [token, $"{token}|{payload}", (long)ttl.TotalMilliseconds, (long)RedisScripts.ScopeIdleExpiry.TotalSeconds]);
                return (long)reply == 1;
            },
            CorrelationId,
            cancellationToken);
        return result.Succeeded && result.Value;
    }

    public async ValueTask<InvalidationResult> InvalidateAsync(IReadOnlyCollection<CacheScope> scopes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        if (scopes.Count == 0)
        {
            return InvalidationResult.Done;
        }

        try
        {
            var result = await guard.RunAsync(
                async () =>
                {
                    var current = await epoch.CurrentAsync(cancellationToken)
                        ?? throw new InvalidOperationException("The cache epoch is not known.");
                    var database = connection.Database;
                    await Task.WhenAll(scopes.Select(scope => database.StringSetAsync(scope.Key(current), NewToken(current), RedisScripts.ScopeIdleExpiry)));
                    return true;
                },
                CorrelationId,
                cancellationToken);
            if (result.Succeeded)
            {
                return InvalidationResult.Done;
            }
        }
        catch (OperationCanceledException)
        {
            // the invalidator's own limit ran out: fall through to the epoch
        }

        // The tokens could not be replaced. The write has just succeeded in the database, so raise the epoch there (research R101).
        if (await epoch.RaiseAsync(cancellationToken) && await epoch.CurrentAsync(cancellationToken) is { } raised)
        {
            if (limiter.TryPass("invalidation-epoch", out var suppressed))
            {
                CacheLog.InvalidationRaisedEpoch(logger, raised, suppressed);
            }

            return InvalidationResult.EpochRaised;
        }

        if (limiter.TryPass("invalidation-failed", out var failedSuppressed))
        {
            CacheLog.InvalidationAndEpochFailed(logger, failedSuppressed);
        }

        return InvalidationResult.Failed;
    }

    private static string NewToken(long epochValue) => $"{epochValue.ToString(CultureInfo.InvariantCulture)}.{Guid.NewGuid():N}";
}
