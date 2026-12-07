# Contract: metrics, logs and readiness

**Feature**: 011-redis-cache | Rules: spec FR-1116, FR-1117, User Story 4 | Decisions: research R103, R107

## Meter `Acme.Ticketing.Cache` (added to the OpenTelemetry metrics setup)

| Instrument | Type | Tags | Counts |
|---|---|---|---|
| `cache.hits` | counter | `kind` | A read answered from the cache |
| `cache.misses` | counter | `kind` | A read the cache had no usable answer for, answered from the database and offered to the cache |
| `cache.fallbacks` | counter | `kind`, `reason` | A read answered from the database because the cache could not be used |
| `cache.invalidations` | counter | `kind`, `outcome` | One write's invalidation, per affected kind |

Tag values:

| Tag | Values |
|---|---|
| `kind` | `venue`, `ticket-type`, `event` |
| `reason` | `timeout`, `circuit-open`, `error`, `epoch-pending`, `unreadable`, `shape-mismatch` |
| `outcome` | `done`, `epoch` (tokens could not be replaced, epoch raised instead), `failed` |

A list read counts under its kind. A read is exactly one of hit, miss or fallback. **No tag holds a tenant,
a user, an item ID, a key or any content**, so cardinality is at most 3 × 6.

## Log events (`ILogger<T>`, source-generated messages, Infrastructure and Application)

| Level | Event | Fields | Rate limit |
|---|---|---|---|
| Warning | Cache call failed | `reason`, exception type, `correlationId` (when in a request), suppressed count | one per reason per 30 s |
| Warning | Circuit opened / closed | consecutive failures, open seconds | on each change |
| Warning | Invalidation failed, epoch raised | `epoch` | one per 30 s, with the suppressed count |
| Error | Invalidation and epoch both failed (`epoch-pending`) | | one per 30 s |
| Warning | Memory provider in use outside Development | | once at start |
| Information | Cache enabled at start | provider, ttl, timeout | once at start |

Never logged: cached content, keys (they hold tenant and item IDs), the connection string, the shape version.
Messages go through the existing masking configuration; the connection string is not a field of any message.

## Readiness

`CacheHealthCheck` (name `cache`, tag `ready`) is registered only when the cache is enabled. It reports
`Degraded` while the breaker is open, `Healthy` otherwise, and never `Unhealthy`. It reads the breaker's state and
does not call Redis. A degraded cache still gives HTTP 200 on `/health/ready`, because the service is correct
without it (spec FR-1109).
