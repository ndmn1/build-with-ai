using Acme.Ticketing.Application.Caching;

namespace Acme.Ticketing.UnitTests.Application.Caching;

/// <summary>
/// A dictionary that implements <see cref="IReadCache"/> with the port's token rules (contracts/cache-port.md "Test fake") and can be told to be
/// unavailable, slow, to lose a scope token, or to fail invalidation.
/// </summary>
public sealed class FakeReadCache : IReadCache
{
    private readonly Dictionary<string, string> _scopes = [];
    private readonly Dictionary<string, string> _entries = [];
    private readonly Lock _gate = new();

    public FallbackReason? UnavailableReason { get; set; }

    public bool FailInvalidation { get; set; }

    public bool LoseScopeTokens { get; set; }

    /// <summary>Awaited at the start of every lookup, to hold a read.</summary>
    public Func<Task>? BeforeLookup { get; set; }

    /// <summary>Awaited just before a store is applied, to hold a read between its load and its store.</summary>
    public Func<Task>? BeforeStore { get; set; }

    public List<(string Key, TimeSpan Ttl)> Stores { get; } = [];

    public List<IReadOnlyCollection<CacheScope>> Invalidations { get; } = [];

    public int Lookups { get; private set; }

    public string? ValueOf(CacheEntryKey key)
    {
        lock (_gate)
        {
            return _entries.GetValueOrDefault(key.Key);
        }
    }

    /// <summary>Writes a value directly, as a damaged or foreign one.</summary>
    public void Put(CacheEntryKey key, string value)
    {
        lock (_gate)
        {
            _entries[key.Key] = value;
        }
    }

    public async ValueTask<CacheLookup> LookupAsync(CacheEntryKey key, CancellationToken cancellationToken)
    {
        if (BeforeLookup is { } hold)
        {
            await hold();
        }

        lock (_gate)
        {
            Lookups++;
            if (UnavailableReason is { } reason)
            {
                return CacheLookup.Unavailable(reason);
            }

            var scopeKey = key.Scope.Key(0);
            if (LoseScopeTokens)
            {
                return CacheLookup.Miss(Guid.NewGuid().ToString("N"));
            }

            if (!_scopes.TryGetValue(scopeKey, out var token))
            {
                // like the real providers: a missing scope gets its token now, so concurrent readers share it
                _scopes[scopeKey] = token = Guid.NewGuid().ToString("N");
            }

            if (_entries.TryGetValue(key.Key, out var stored) && stored.IndexOf('|', StringComparison.Ordinal) is var at and > 0)
            {
                return stored[..at] == token ? CacheLookup.Hit(token, stored[(at + 1)..]) : CacheLookup.Miss(token);
            }

            return stored is null ? CacheLookup.Miss(token) : CacheLookup.Hit(token, stored);
        }
    }

    public async ValueTask<bool> StoreAsync(CacheEntryKey key, string token, string payload, TimeSpan ttl, CancellationToken cancellationToken)
    {
        if (BeforeStore is { } hold)
        {
            await hold();
        }

        lock (_gate)
        {
            if (UnavailableReason is not null || ttl <= TimeSpan.Zero)
            {
                return false;
            }

            var scopeKey = key.Scope.Key(0);
            if (!_scopes.TryGetValue(scopeKey, out var current))
            {
                _scopes[scopeKey] = current = token;
            }

            if (current != token)
            {
                return false;
            }

            _entries[key.Key] = $"{token}|{payload}";
            Stores.Add((key.Key, ttl));
            return true;
        }
    }

    public ValueTask<InvalidationResult> InvalidateAsync(IReadOnlyCollection<CacheScope> scopes, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            Invalidations.Add(scopes);
            if (FailInvalidation)
            {
                return ValueTask.FromResult(InvalidationResult.Failed);
            }

            foreach (var scope in scopes)
            {
                _scopes[scope.Key(0)] = Guid.NewGuid().ToString("N");
            }

            return ValueTask.FromResult(InvalidationResult.Done);
        }
    }
}
