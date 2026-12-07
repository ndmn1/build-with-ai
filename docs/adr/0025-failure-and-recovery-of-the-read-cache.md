# 0025. Failure and recovery of the read cache

- Status: Accepted
- Date: 2026-12-05
- Feature: 011-redis-cache
- Related: R101, R103, R107, R110; INT-04, OBS-04, OBS-05, SEC-04; FR-1109–FR-1111, FR-1114, FR-1116–FR-1118; SC-1103–SC-1105

## Context

A cache must never make the service wrong or unavailable. When Redis is slow, down or restarted, reads must still be answered from the
database, a write must still succeed, and after Redis returns no copy may show an answer from before a write. The failing component
is also the one an invalidation needs, so the cache cannot fix itself.

## Decision

- **Every cache call goes through `CacheGuard`**: a waiting limit (`Cache:OperationTimeoutMilliseconds`, default 200 ms), the
  circuit breaker and the conversion of every provider failure into a fallback reason (`timeout`, `circuit-open`, `error`,
  `epoch-pending`, `unreadable`, `shape-mismatch`). The caller's own cancellation is the only exception that passes through.
- **Circuit breaker.** After `Cache:Breaker:FailuresBeforeOpen` consecutive failures it opens for `Cache:Breaker:OpenSeconds`; while
  open, calls fail at once, so an outage costs the waiting limit a few times per period and not once per request. One probe
  closes or reopens it. It is hand-written (about 60 lines, tested with `FakeTimeProvider`): Polly stays confined to HTTP clients.
- **The service starts without Redis** (`AbortOnConnectFail=false`) and reads are correct from the first request.
- **A failed invalidation raises the database epoch.** The scope key contains an epoch read from the one-row table `cache_epoch`.
  If replacing a token fails, the adapter raises the epoch (`UPDATE cache_epoch SET epoch = epoch + 1`) and adopts it; every kept
  answer is then unusable. If that fails too, lookups and stores answer "unavailable (epoch-pending)" until a retry (at most once a
  second) succeeds; the write itself succeeded. Other copies re-read the epoch before their first cache use after any failure of
  their own, and otherwise every `Cache:EpochCheckSeconds`. A restarted copy reads it on first use. The precedent for a small
  Infrastructure bookkeeping table is `job_leases` (ADR 0020).
- **Two stated bounds.** (1) *Partial partition*: a copy that never saw a failure learns of another copy's epoch raise at its next
  check, so for up to `Cache:EpochCheckSeconds` it can answer from kept answers older than that write. (2) *Crash between commit and
  invalidation*: if a process dies after the commit and before it invalidates, kept answers older than that write live until their
  time to live (default 5 minutes). Both are accepted and shown in the tests (the first with a fault proxy per copy).
- **Observability.** The meter `Acme.Ticketing.Cache` counts hits, misses, fallbacks (tag `reason`) and invalidations (tag
  `outcome`); no tag holds a tenant, user, ID, key or content. Warnings are rate-limited to one per reason per 30 seconds with the
  suppressed count. `CacheHealthCheck` (`cache`, tag `ready`, registered only when enabled) reports `Degraded` while the breaker is
  open and never `Unhealthy`, and does not call Redis. Never logged: cached content, keys, the connection string.
- **The connection string is a secret** (`Cache:Redis:ConnectionString`): not in `appsettings*.json`, required and parseable only
  when the cache is on with the Redis provider, and a validation message names the key and never repeats the value (`SEC-04`).

## Alternatives considered

- **Flush Redis on failure.** The failing component is Redis.
- **An in-memory list of pending invalidations.** Lost on restart and unknown to other copies.
- **A transactional outbox with a worker.** Closes the crash bound, at the cost of a table written on every change, a worker and a
  check on every read, for a window of a few milliseconds in a rare event.
- **A short time to live as the only protection.** Violates FR-1106 and SC-1102.
- **Reading a version from the database on every cached read.** Defeats the cache.
- **Requiring Redis persistence and replication.** An operations promise, not a guarantee in code.
- **A Polly pipeline.** Heavier than needed for one dependency and harder to test with a fake clock.

## Consequences

- An unreachable Redis changes no answer; the whole integration suite is run with the cache off, on, and on but unreachable
  (`ACME_TEST_CACHE`, two extra CI jobs).
- Operations needs no action after an outage: no restart, no flush. A degraded cache shows in `/health/ready` details and in the
  `cache.fallbacks` counter.
- `cache_epoch` is the only schema change of the feature; it is additive and the migration is not applied automatically in
  Production (`DAT-03`).
- When feature 012 adds messaging, a pushed invalidation could shorten both stated bounds.
