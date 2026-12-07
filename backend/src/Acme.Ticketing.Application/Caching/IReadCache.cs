namespace Acme.Ticketing.Application.Caching;

/// <summary>
/// The read cache port (feature 011 contracts/cache-port.md). Every provider keeps the same rules: no exception leaves it
/// except the caller's own cancellation, every wait is bounded, a stored answer is usable only while its scope token is
/// still current, and every entry expires.
/// </summary>
public interface IReadCache
{
    /// <summary>One round trip. Never throws except <see cref="OperationCanceledException"/> from the caller's token.</summary>
    ValueTask<CacheLookup> LookupAsync(CacheEntryKey key, CancellationToken cancellationToken);

    /// <summary>
    /// Keeps the answer only if the scope's token is still <paramref name="token"/>. <paramref name="ttl"/> must be above
    /// zero (no entry without an expiry). Returns <see langword="true"/> when stored; <see langword="false"/> when refused
    /// (token replaced) or when the cache is unavailable.
    /// </summary>
    ValueTask<bool> StoreAsync(CacheEntryKey key, string token, string payload, TimeSpan ttl, CancellationToken cancellationToken);

    /// <summary>Replaces the token of every scope. Never throws. <see cref="InvalidationResult.Failed"/> only when neither the tokens nor the epoch fallback could be made unusable.</summary>
    ValueTask<InvalidationResult> InvalidateAsync(IReadOnlyCollection<CacheScope> scopes, CancellationToken cancellationToken);
}

public enum CacheLookupStatus
{
    Hit,
    Miss,
    Unavailable,
}

/// <summary>The <c>reason</c> tag of <c>cache.fallbacks</c> (contracts/telemetry.md).</summary>
public enum FallbackReason
{
    Timeout,
    CircuitOpen,
    Error,
    EpochPending,
    Unreadable,
    ShapeMismatch,
}

public enum InvalidationResult
{
    /// <summary>The scope tokens were replaced.</summary>
    Done,

    /// <summary>The tokens could not be replaced, so the epoch was raised instead (every kept answer is unusable).</summary>
    EpochRaised,

    /// <summary>Neither worked. Reads fall back to the database until the epoch bump succeeds.</summary>
    Failed,
}

/// <summary>
/// The result of a lookup. <see cref="Token"/> is always set: the scope's current token, or a fresh one when the scope has
/// none. <see cref="Payload"/> only on a hit, <see cref="Reason"/> only when unavailable.
/// </summary>
public sealed record CacheLookup(CacheLookupStatus Status, string Token, string? Payload = null, FallbackReason? Reason = null)
{
    public static CacheLookup Hit(string token, string payload) => new(CacheLookupStatus.Hit, token, payload);

    public static CacheLookup Miss(string token) => new(CacheLookupStatus.Miss, token);

    public static CacheLookup Unavailable(FallbackReason reason) => new(CacheLookupStatus.Unavailable, string.Empty, null, reason);
}
