namespace Acme.Ticketing.Infrastructure.Caching;

/// <summary>The Lua script of the compare-and-store (research R100). Both keys carry the tenant's hash tag, so it is cluster-safe.</summary>
internal static class RedisScripts
{
    /// <summary>The scope key's idle expiry: an expired or evicted scope key only means a new token (contracts/cache-port.md rule 5).</summary>
    public static readonly TimeSpan ScopeIdleExpiry = TimeSpan.FromDays(7);

    /// <summary>
    /// KEYS[1] scope key, KEYS[2] entry key; ARGV[1] token, ARGV[2] stored value, ARGV[3] entry ttl in milliseconds, ARGV[4] scope expiry in
    /// seconds. Creates a missing scope key with the reader's token, stores only if the token is still the scope's, and returns 1 or 0.
    /// </summary>
    public const string CompareAndStore = """
        local current = redis.call('GET', KEYS[1])
        if not current then
          redis.call('SET', KEYS[1], ARGV[1], 'EX', ARGV[4])
          current = ARGV[1]
        end
        if current == ARGV[1] then
          redis.call('SET', KEYS[2], ARGV[2], 'PX', ARGV[3])
          redis.call('EXPIRE', KEYS[1], ARGV[4])
          return 1
        end
        return 0
        """;
}
