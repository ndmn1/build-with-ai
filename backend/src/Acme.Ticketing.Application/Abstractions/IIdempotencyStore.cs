namespace Acme.Ticketing.Application.Abstractions;

/// <summary>
/// Claims, completes and releases <c>Idempotency-Key</c>s of the current organizer (API-10, research R57). A key belongs to
/// one caller in one organizer. Each call commits on its own, outside any business transaction, so a concurrent duplicate
/// sees the claim at once. The table implementation is the seam for a shared cache store in Phase 2 (INT-04).
/// </summary>
public interface IIdempotencyStore
{
    /// <summary>
    /// Claims <paramref name="key"/> for a request with <paramref name="fingerprint"/>: a new key, an expired record or a
    /// lapsed lease is claimed; otherwise the answer says what the earlier request left behind.
    /// </summary>
    Task<IdempotencyClaim> TryClaimAsync(string callerId, string key, byte[] fingerprint, CancellationToken cancellationToken);

    /// <summary>Stores the final response of a claimed key, for replay during the retention period.</summary>
    Task CompleteAsync(string callerId, string key, StoredResponse response, CancellationToken cancellationToken);

    /// <summary>Deletes the claim, so a retry with the same key is processed again.</summary>
    Task ReleaseAsync(string callerId, string key, CancellationToken cancellationToken);
}

/// <summary>A response kept for replay: status, the exact body sent and the <c>Location</c> header, if any.</summary>
public sealed record StoredResponse(int Status, string Body, string? Location);

/// <summary>The outcome of <see cref="IIdempotencyStore.TryClaimAsync"/>.</summary>
public abstract record IdempotencyClaim
{
    private IdempotencyClaim()
    {
    }

    /// <summary>The caller may process the request.</summary>
    public sealed record Claimed : IdempotencyClaim;

    /// <summary>The first request with this key is still running (409).</summary>
    public sealed record InProgress : IdempotencyClaim;

    /// <summary>The key was used for a different request (422).</summary>
    public sealed record Mismatch : IdempotencyClaim;

    /// <summary>The same request finished: replay its response.</summary>
    public sealed record Completed(StoredResponse Response) : IdempotencyClaim;
}
