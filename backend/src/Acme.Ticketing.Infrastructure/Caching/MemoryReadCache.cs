using Acme.Ticketing.Application.Caching;

namespace Acme.Ticketing.Infrastructure.Caching;

/// <summary>
/// The single-copy provider (research R104): the same token and expiry rules as the Redis provider in one process, for local
/// runs without Docker and for tests. A write on another copy cannot reach it, so it is correct for one running copy only.
/// </summary>
public sealed class MemoryReadCache(TimeProvider clock) : IReadCache
{
    private const int PurgeAbove = 10_000;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, string> _scopes = [];
    private readonly Dictionary<string, (string Value, DateTimeOffset ExpiresAt)> _entries = [];

    public ValueTask<CacheLookup> LookupAsync(CacheEntryKey key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (_gate)
        {
            if (!_scopes.TryGetValue(key.Scope.Key(0), out var token))
            {
                // a missing scope gets its token now, so concurrent readers share it and single-flight can work
                _scopes[key.Scope.Key(0)] = token = NewToken();
                return ValueTask.FromResult(CacheLookup.Miss(token));
            }

            if (_entries.TryGetValue(key.Key, out var entry))
            {
                if (entry.ExpiresAt <= clock.GetUtcNow())
                {
                    _entries.Remove(key.Key);
                }
                else if (TokenOf(entry.Value) is var kept && string.Equals(kept, token, StringComparison.Ordinal))
                {
                    return ValueTask.FromResult(CacheLookup.Hit(token, entry.Value[(kept.Length + 1)..]));
                }
            }

            return ValueTask.FromResult(CacheLookup.Miss(token));
        }
    }

    public ValueTask<bool> StoreAsync(CacheEntryKey key, string token, string payload, TimeSpan ttl, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentException.ThrowIfNullOrEmpty(token);
        ArgumentNullException.ThrowIfNull(payload);
        if (ttl <= TimeSpan.Zero)
        {
            return ValueTask.FromResult(false);
        }

        lock (_gate)
        {
            var scopeKey = key.Scope.Key(0);
            if (!_scopes.TryGetValue(scopeKey, out var current))
            {
                _scopes[scopeKey] = current = token;
            }

            if (!string.Equals(current, token, StringComparison.Ordinal))
            {
                return ValueTask.FromResult(false);
            }

            if (_entries.Count >= PurgeAbove)
            {
                var now = clock.GetUtcNow();
                foreach (var expired in _entries.Where(e => e.Value.ExpiresAt <= now).Select(e => e.Key).ToList())
                {
                    _entries.Remove(expired);
                }
            }

            _entries[key.Key] = ($"{token}|{payload}", clock.GetUtcNow() + ttl);
            return ValueTask.FromResult(true);
        }
    }

    public ValueTask<InvalidationResult> InvalidateAsync(IReadOnlyCollection<CacheScope> scopes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        lock (_gate)
        {
            foreach (var scope in scopes)
            {
                _scopes[scope.Key(0)] = NewToken();
            }
        }

        return ValueTask.FromResult(InvalidationResult.Done);
    }

    private static string NewToken() => Guid.NewGuid().ToString("N");

    private static string TokenOf(string value) => value[..value.IndexOf('|', StringComparison.Ordinal)];
}
