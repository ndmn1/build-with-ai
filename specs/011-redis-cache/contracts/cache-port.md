# Contract: the cache port

**Feature**: 011-redis-cache | Rules: spec FR-1101 to FR-1113, FR-1115 | Decisions: research R97–R101, R103

This is an internal contract between the Application layer (decorators, `CachedReader`) and any provider
(Redis, memory, a test fake). The HTTP API does not change, so there is no HTTP contract in this feature.

## The interface (Application, `IReadCache`)

```csharp
public interface IReadCache
{
    // One round trip. Never throws except OperationCanceledException from the caller's token.
    ValueTask<CacheLookup> LookupAsync(CacheEntryKey key, CancellationToken cancellationToken);

    // Keeps the answer only if the scope's token is still `token`. ttl must be > 0 (no entry without an expiry).
    // Returns true when stored; false when refused (token replaced) or when the cache is unavailable.
    ValueTask<bool> StoreAsync(CacheEntryKey key, string token, string payload, TimeSpan ttl, CancellationToken cancellationToken);

    // Replaces the token of every scope. Never throws. Returns false only when neither the tokens nor the
    // fallback (epoch) could be made unusable.
    ValueTask<InvalidationResult> InvalidateAsync(IReadOnlyCollection<CacheScope> scopes, CancellationToken cancellationToken);
}
```

`CacheLookup(Status, Token, Payload, Reason)` with `Status` `Hit | Miss | Unavailable` (data-model.md).
`InvalidationResult` is `Done`, `EpochRaised` or `Failed`.

## Rules every provider keeps

1. **No exceptions out.** Any provider failure (connection, timeout, script error, unreadable reply) becomes
   `Unavailable` with a `FallbackReason`, `false` from `StoreAsync`, or `EpochRaised`/`Failed` from
   `InvalidateAsync`. Only the caller's own cancellation is rethrown (FR-1109).
2. **Bounded wait.** Each call waits at most `Cache:OperationTimeoutMilliseconds`, then returns as
   unavailable (FR-1109). While the breaker is open, a call returns at once without touching the network
   (FR-1110).
3. **Token check.** `LookupAsync` returns `Hit` only when the value's token equals the scope's current token.
   When the scope has no token, `Token` is a fresh random value and `Status` is `Miss`.
4. **Compare-and-store.** `StoreAsync` stores only if the scope's token still equals `token`, atomically. When
   the scope has no token, it is created with `token` first (FR-1112).
5. **Expiry.** Every stored entry expires after `ttl`. Scope keys also expire (7 days idle); an expired or
   evicted scope key only means a new token, so old answers stay unusable (FR-1104).
6. **Invalidation is final.** After `InvalidateAsync` returns `Done` or `EpochRaised`, no answer stored under
   the old tokens can be returned by any later `LookupAsync` on any copy that has seen the failure, or
   that checks the epoch (R101).
7. **Tenant in every key.** A key is built only from a `CacheEntryKey`, whose first segment is the tenant ID.
   A provider never builds a key from anything else.
8. **Content is opaque.** The provider never reads the payload, logs it, or puts it in a tag.

## What the decorators do with it (R97, R99, R100)

| Operation | Steps |
|---|---|
| Cached read | build the key from the tenant (from the token) and the request → `LookupAsync` → `Hit`: decode (wrong shape or unreadable → fallback) → return; `Miss`/`Unavailable`: load from the inner service (single-flight per key and token) → return → `StoreAsync` under the looked-up token |
| Write | call the inner service → in `finally`, `InvalidateAsync(ScopesFor(write))` without the caller's cancellation → return or rethrow the inner result unchanged |
| Ticket type read | as a cached read for the fields; on a hit the three live figures come from `IOrderRepository.GetTicketCountsAsync` at request time (R102) |

The inner service's exceptions (`NotFoundException`, `DomainValidationException`, `ConflictException`)
are never cached and pass through unchanged.

## Invalidation table (one method: `CacheInvalidator.ScopesFor`)

| Write | Scopes replaced |
|---|---|
| Venue create | `venues` |
| Venue update, delete | `venues`, `events` |
| Event create, update | `events` |
| Event delete | `events`, `ticket-types:{eventId}` |
| Ticket type create, update, delete | `ticket-types:{eventId}` |
| Seeder (per seeded tenant) | `venues`, `events`, and `ticket-types:{eventId}` of each seeded event |

## Providers

| Provider | Class | Notes |
|---|---|---|
| Redis | `RedisReadCache` | `MGET {scopeKey} {entryKey}`; one script for compare-and-store; `SET` for invalidation; guard, breaker and epoch (R101, R103) |
| Memory | `MemoryReadCache` | Same rules in one process; correct for one copy only; no guard or epoch needed |
| Test fake | in the test projects | A dictionary that can be told to fail, delay or lose a token |
| Off | none | The decorators are not registered (FR-1114) |
