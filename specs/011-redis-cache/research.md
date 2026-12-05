# Research: Read Cache for Venues, Ticket Types and Events

**Feature**: 011-redis-cache | **Date**: 2026-12-05

Decisions R97–R112 continue the numbering of 006 (R96 was the last). No `NEEDS CLARIFICATION` remained after
`/speckit-clarify` (one question: the cache is off by default). These are the design choices the spec leaves
open.

## R97. Where the cache sits: decorators over the three services (FR-1103, FR-1108, FR-1115)

**Decision**: `CachedVenueService`, `CachedEventService` and `CachedTicketTypeService` implement the existing
`IVenueService`, `IEventService` and `ITicketTypeService` and wrap the concrete service. Reads go through the
cache. Writes call the inner service and then invalidate (R99). When the cache is enabled, `IEventService` and
the others resolve to the decorator; when it is off they resolve to the concrete service, so "off" is exactly
the code that ran before.

**Rationale**:
- Controllers call these interfaces after the `[Authorize]` policy and the active-organizer check, so the
  permission check always comes first (FR-1103) without any new code.
- The write paths (`UpdateAsync`, `DeleteAsync`, order placing) never call a service's `GetAsync`. They read
  through repositories inside a transaction under row locks (`LockAsync`, `GetForChangeAsync`,
  `FindAsync`). A cache at the service level therefore cannot influence a write (FR-1108) by construction.
- The cached unit is the response record, which already hides the entity, the tenant and the deletion fields
  (`API-08`). Nothing a repository returns (tracked entities with navigation properties) has to be
  serialized.
- Services and their tests do not change (FR-1115).

**Alternatives**:
- *Decorate the repositories* (what `docs/integrations.md` proposed). `GetByIdAsync` is used by write paths,
  so a cached repository read would feed version checks and capacity rules, and entities would have to be
  serialized. It would need a second, uncached interface for writers. Rejected; the integrations document is
  corrected as part of FR-1121.
- *Cache in the controllers or an ASP.NET response cache.* It would sit before or around authorization and
  could not be tenant-aware without re-implementing the policies. Rejected (FR-1103).
- *A generic decorator or interceptor library.* Three small classes are clearer and each has different
  invalidation and live-figure rules.

## R98. What is kept, and the key grammar (FR-1101, FR-1102, FR-1105)

**Decision**: Six cached reads in three **scopes**:

| Scope | Name | Holds | Module / entity in the key |
|---|---|---|---|
| Venues of a tenant | `venues` | one venue, venue list pages | `venues` / `venue` |
| Events of a tenant | `events` | one event, event list pages | `events` / `event` |
| Ticket types of one event | `ticket-types:{eventId}` | one ticket type, ticket type list pages of that event | `ticket-types` / `ticket-type` |

An **entry key** is `{tenantId}:{module}:{entity}:{id}` for one item and
`{tenantId}:{module}:{entity}:list:{queryHash}` for a list page. Its value is `{token}|{shapeVersion}|{json}`
(R100, R105). A **scope key** is `{tenantId}:{module}:scope:{scopeName}:e{epoch}` and holds the scope's current
token (R99, R101). `{tenantId}` is written with literal braces (`{0193…}`): it is the hash tag, so all keys of
one tenant live in one slot if Redis is ever run as a cluster, which the script of R100 needs. The key begins
with the tenant (FR-1105, principle II) and the module and entity follow. The token is not in the key but in
the value: a stored answer is usable only while its token equals the scope key's current token, so replacing
the token makes it unusable (R99).

`queryHash` is the SHA-256 (base64url) of a **canonical form** of the list query, built by reflection over
all public properties of the query record sorted by name, formatted with the invariant culture and `O` for
dates. Adding a property to `ListEventsQuery`, `ListVenuesQuery` or `ListTicketTypesQuery` changes the form
automatically, so a new filter can never share a key with a request that differs only in it. A unit test
asserts that two queries differing in any single property get different keys. Page size is bounded by the
endpoint's validator before the decorator runs (max 100, FR spec edge case), so no oversized page is kept.

Not cached: anything that throws (404, validation, conflict), and everything outside the six reads (FR-1102).
A missing item is never stored as "not found": the loader throws `NotFoundException`, which passes through.
A newly created item is therefore readable at once, and the spec's "cached not found" edge case cannot occur.

**Rationale**: One token per scope instead of one per entry keeps invalidation to a handful of commands
however many list shapes exist. Splitting `ticket-types` by event means one event's price change does not
discard every other event's ticket types on a sale day.

**Alternatives**: one scope per tenant (simple, but a busy event's ticket type edit would clear all of the
tenant's answers); per-entity tokens (a list would need a token per item it contains); key patterns with
`SCAN`/`UNLINK` (not atomic, linear in keyspace, and unsafe against a concurrent read, see R99).

## R99. Invalidation by replacing scope tokens (FR-1106, FR-1112)

**Decision**: A write replaces the token of each scope it can change with a new random value
(`SET {scopeKey} {newToken}`). Entries made under the old token are never read again and expire on their TTL.
The decorators call `CacheInvalidator` **after** the inner write returns, **in a `finally`**, so that:
- a refused write (validation, 409 conflict) invalidates harmlessly, which covers the case where the outcome
  is unknown (a timeout after the commit);
- a cancelled request (client gone, shutdown) still invalidates, because invalidation ignores the caller's
  token (it has its own short timeout from `Cache:OperationTimeoutMilliseconds`);
- invalidation never throws: `InvalidateAsync` returns a result, and the failure path is R101.

What each write invalidates (FR-1106; the table is one method, `CacheInvalidator.ScopesFor`, with a unit test
per row):

| Write | Scopes replaced | Why |
|---|---|---|
| Venue create | `venues` | Lists change. No event shows a venue that did not exist |
| Venue update | `venues`, `events` | Events show the venue name |
| Venue delete | `venues`, `events` | Events must not show it; deleted events lose their venue link |
| Event create | `events` | Lists change |
| Event update | `events` | The event and every list. Ticket type answers hold no event field |
| Event delete | `events`, `ticket-types:{eventId}` | The event is gone, so its ticket types answer 404 |
| Ticket type create, update, delete | `ticket-types:{eventId}` | The item, its list and the list's `ticketsOffered` total |

The ticket type answer holds no event field and the event answer holds no ticket type data, so these are the
complete dependencies; the unit test reads the response records' properties and fails if one gains a field
from another scope without an entry in this table being reviewed (a documented, reviewed list rather than
inferred magic).

**Race safety (FR-1112)**: a read takes the scope token **before** it reads the database, and stores its
answer with a compare-and-set on that token (R100). If a write replaced the token meanwhile, the store is
refused and the old answer is dropped. There is no window in which an answer read before the write is stored
as current.

**Rationale**: Deleting keys by pattern cannot be made safe: a read that started before the delete can store
its old answer after it. Replacing a token turns "which answers are valid" into one value that the store
checks atomically.

**Alternatives**: deleting known keys (cannot enumerate list keys); short TTL only (breaks FR-1106 and
SC-1102); a version number read from the database on every read (defeats the cache); `HybridCache` tags
(see R104).

## R100. Compare-and-store, single-flight, and the burst bound (FR-1110, FR-1112, SC-1106)

**Decision**:

*Lookup* is a single `MGET {scopeKey} {entryKey}`. The token lives in the value, not in the entry key (a
reader does not know the token before it asks, and putting it in the key would cost a second round trip). The
reader accepts the value only if its token equals the scope key's token, and otherwise treats it as a miss.
When the scope key is missing (new scope, expired, evicted, new epoch) the reader makes up a new random token
for its own use; the store script creates the scope key with it if it is still missing. Entries of an old
token are overwritten by the next store or expire on their TTL.

*Store* is one Lua script with both keys declared: if the scope key is missing, create it with the reader's
token; if it equals the reader's token, `SET {entryKey} {value} EX {ttl}` and refresh the scope key's
expiry; otherwise do nothing and return 0. One atomic round trip.

*Single-flight*: `CachedReader` keeps a per-process dictionary of loads in progress keyed by
`(entryKey, token)`. The first reader for a key and token runs the loader; readers that arrive for the same
key and token while it runs wait for its result. Keying by token matters: a reader that arrives after a write
has a new token and starts its own load, so nobody receives an answer read before an acknowledged write
(SC-1102). If the leader's load fails or is cancelled, each waiter runs the loader itself
with its own token and its own cancellation (a leader's cancellation must not fail other requests).

*Bound*: on one copy, 100 simultaneous reads of one unkept answer cause 1 database read, and at most 2 if the
leader fails (the test asserts at most 2). With N copies the bound is one per copy. That is the "small, fixed
number" of SC-1106. Cross-copy single-flight (a lock in Redis) is not added: it adds a wait and a failure mode
for a read that costs one indexed query.

**Rationale**: a scope key that lives next to the entries, a token checked on both sides, and one script give
the guarantee without transactions or retry loops.

**Alternatives**: `WATCH`/`MULTI`/`EXEC` (more round trips and a retry loop); storing the token in the key
(needs a first round trip to learn the token, so two round trips per hit); `SET NX` locks per key across copies
(extra waiting and lock-expiry cases).

## R101. A failed invalidation and recovery: the database epoch (FR-1111)

**Decision**: The scope key's name contains an **epoch**, `…:scope:{name}:e{epoch}`, read from a one-row
database table `cache_epoch` (data-model.md). Raising the epoch makes every scope key a name nobody has
written, so every scope starts with a new token and every kept answer is unusable at once.

The Redis adapter keeps the epoch in memory (`CacheEpoch`) and works like this:

1. **Normal write**: invalidation replaces the scope tokens in Redis (R99). The epoch is not touched.
2. **Invalidation fails** (error, timeout, breaker open): the adapter immediately raises the epoch in the
   database (`UPDATE cache_epoch SET epoch = epoch + 1`, then reads the value) and adopts it. The write has
   just succeeded in the database, so the database is reachable. No answer kept before this write can match
   a scope key of the new epoch.
3. **If raising the epoch fails too**: the adapter records `bumpPending` and answers every lookup and store
   with `Unavailable` (reason `epoch-pending`) until the bump succeeds (retried at most once a second). While
   it is pending, reads go to the database. The write itself still succeeds (FR-1109).
4. **Another copy** re-reads the epoch from the database (a) before its first cache use after any failed
   cache call or breaker transition of its own ("distrust"), and (b) otherwise at least every
   `Cache:EpochCheckSeconds` (default 2). A read in the cache path that finds the epoch changed uses new scope
   keys and misses.
5. **After a restart** the epoch is read from the database on first use, so a restarted copy never trusts
   scope keys of an epoch that was replaced while it was down.

**What this guarantees**: after the cache returns from an outage in which something was written, no read from
a copy that saw the outage shows content from before the write (SC-1105). Both effects need no operator
action and no restart.

**Stated bounds (surfaced to the user; the spec's wording is stronger in two corner cases)**:
- *Partial partition.* Copy A cannot reach Redis, copy B can. A's write cannot invalidate; A raises the
  epoch. B never failed, so it learns of it at its next epoch check: for up to `Cache:EpochCheckSeconds` B can
  still answer from kept answers older than A's write. This needs a fault that only some copies see; with
  all copies seeing the same cache state, the guarantee holds as stated.
- *Crash between commit and invalidation.* If a process dies after the database commit and before it
  invalidates, the write was never acknowledged. Kept answers older than that write can then live until their
  TTL (default 5 minutes, FR-1104). A transactional outbox would close it, at the cost of a table written on
  every change, a worker, and a read-side check on every read; the window is the span of a few
  milliseconds in a rare event. Accepted, recorded in ADR 0025.

**Rationale**: the cache can fail in the one place that the invalidation needs; only the database is a second
shared, durable place all copies can read. Reading one row every two seconds per copy is negligible, and the
row is written only when invalidation fails.

**Alternatives**: *flush Redis on failure* (the failing component is Redis); *in-memory "pending
invalidations" list* (lost on restart, unknown to other copies); *outbox table plus worker* (cost above, and
still no guard on reads); *short TTL as the only protection* (violates FR-1106 and SC-1102); *give the Redis
data a version from the database on every read* (a database read per cached read defeats the cache);
*require Redis persistence and replication* (an operations promise, not a guarantee in code).

## R102. Live figures stay live (FR-1107, SC-1107)

**Decision**: `CachedTicketTypeService` keeps a **cached shape** of a ticket type without `TicketsSold`,
`TicketsHeld` and `TicketsAvailable` (`CachedTicketType`, data-model.md). On a hit it reads the three numbers
from `IOrderRepository.GetTicketCountsAsync` (the same call the service uses) and builds the response. On a
miss it calls the inner service, returns its answer (whose figures are fresh) and stores the same answer with
the figures stripped. A list works the same way: the cached page holds items, total, page, size and
`TicketsOffered`; one `GetTicketCountsAsync` call for the page's IDs adds the figures.

`TicketsOffered` (the summed quantity of the event's ticket types) is not a live figure: it changes only when
a ticket type is written, and a write invalidates the scope (R99).

**Rationale**: the figures change with orders and time (a hold ends without any request), and nothing
invalidates on those events. Caching them would show old numbers or need invalidation from the order path and
a timer. One aggregate query per ticket type read stays; the three queries a read cost before (event exists,
ticket type, counts) become one.

**Honest note for SC-1101**: a ticket type hit is not free of database access (the counts query). The
performance test (R111) measures the actual gain; if it is below 40 % at p95, the finding goes back to the
spec, not hidden in the plan.

**Alternatives**: cache the whole response with a short TTL (violates FR-1107 and SC-1107); invalidate on
every order event and run a timer for hold expiry (couples the cache to the order paths and still races);
leave ticket types out (the spec asks for them).

## R103. Failure handling: timeout, breaker, logs (FR-1109, FR-1110, FR-1117)

**Decision**: `CacheGuard` wraps each Redis call:
- **Timeout**: a linked cancellation source with `Cache:OperationTimeoutMilliseconds` (default 200, 10–5000).
  If only the timeout fires the result is `Unavailable(timeout)`; if the caller's token fires,
  `OperationCanceledException` goes through as for any request.
- **Circuit breaker** (`CircuitBreaker`): after `Cache:Breaker:FailuresBeforeOpen` consecutive failures
  (default 5) it opens for `Cache:Breaker:OpenSeconds` (default 15). While open, calls return
  `Unavailable(circuit-open)` at once, so an unavailable cache costs the waiting limit about 5 times per
  period, not once per request. After the period, one probe call is let through; success closes it, failure
  reopens it. Any failure or transition also sets the epoch "distrust" flag (R101).
- **Never an error**: the guard catches `RedisException`, `TimeoutException`, socket and script errors and
  converts them to `Unavailable(error)`. A reply the adapter cannot read is `Unavailable(error)` too.
- **Logs**: one warning per `reason` per 30 seconds with the count of suppressed events, the exception type
  and the correlation ID of the request that hit it if there is one (`ICorrelationContext`). No payload, no
  key (keys hold tenant and item IDs), and no connection string. The interval is a constant, not a setting.
- **Connection**: `AbortOnConnectFail=false`, so the multiplexer connects in the background and the service
  starts without Redis (FR-1114 and User Story 3.6 for "on but down"). The StackExchange.Redis connect and
  command timeouts are set from the same limit.

An unusable or other-shape answer (R105) and any `Unavailable` are counted as fallbacks with a reason:
`timeout`, `circuit-open`, `error`, `epoch-pending`, `unreadable`, `shape-mismatch`.

**Rationale**: the breaker and the timeout are what keep an outage cheap; hand-writing about 60 lines of
breaker for one dependency is clearer and easier to test with `FakeTimeProvider` than a Polly pipeline, and
Polly stays confined to HTTP clients by the architecture test.

**Alternatives**: Polly resilience pipeline (heavier for one use); no breaker (each request pays 200 ms
during an outage, which FR-1110 forbids); log every failure (floods).

## R104. Providers: Redis, Memory, Off; why no first-level cache; why not `HybridCache` (B04)

**Decision**: `Cache:Provider` is `Redis` or `Memory`, used only when `Cache:Enabled` is true. `Off` is not a
provider: it is the absence of the decorators (R97).
- `RedisReadCache` uses `StackExchange.Redis` directly: `MGET`, the store script and `SET`.
- `MemoryReadCache` is a `ConcurrentDictionary` with the same token and expiry rules, using `TimeProvider`. It
  is **correct for one copy only**, logs a warning at start if enabled anywhere but Development, and exists for
  local runs without Docker (and gives the unit tests a real implementation of the port).
- The `B04` answer is "in-memory + Redis". This feature delivers both adapters behind one interface. It does
  **not** stack a per-process cache in front of Redis: a first-level cache cannot see a write made by another
  copy, so a read from it could show an old answer after an acknowledged write, which FR-1106 and SC-1102
  forbid. The port is the extension point: a first-level cache could be added later together with a push
  invalidation (for example from feature 012's messaging), without touching the decorators. This is the
  option `spec.md` Assumptions left to the plan.

**Alternatives**:
- *`IDistributedCache` / `AddStackExchangeRedisCache`* (the example in `INT-04`). It has get, set with expiry
  and remove, but no compare-and-set and no way to hold a token with its entry, so FR-1112 and FR-1111 cannot be
  built on it. The checklist example is an illustration, not a requirement.
- *`HybridCache`.* It adds a per-process first level and stampede protection, and offers tag-based removal. We
  need token checks, an epoch and per-kind counts regardless, and its tag removal is not something we can rely
  on to reach other copies' first levels; adopting it would hide the guarantees we must prove. Not chosen; the
  single-flight in R100 gives the stampede protection.
- *Valkey, KeyDB or another server.* Any Redis-protocol server works with the same adapter; the Compose file
  pins Redis.

## R105. Serialization and the shape version (FR-1113)

**Decision**: Answers are JSON with `System.Text.Json` using web defaults and the same converters as the API
where a response needs them. The stored value is `{token}|{shapeVersion}|{json}`. `shapeVersion` is computed
once per cached type at start: a short SHA-256 of the type's structure (property names and types, recursively,
for the response record and the records it holds). A change to a response record changes the version without
anyone remembering to bump a number, so a rollout never mixes shapes.

On a read, a value with the wrong version, a value that does not split, a value that fails to deserialize, or a
JSON `null` is `Unavailable(shape-mismatch|unreadable)`: ignored, replaced after the database load, counted
as a fallback.

A test round-trips each of the six answers and compares the bytes the API sends on a miss with the bytes on a
hit (dates, decimal scale of a price such as `10.50`, nullables, the venue inside an event).

**Alternatives**: a hand-kept version constant (easy to forget); MessagePack or protobuf (a package and a
schema for answers that are a few hundred bytes; JSON is inspectable with `redis-cli` while debugging);
storing the API's exact response bytes (the envelope belongs to the API layer, which the decorator must not
know).

## R106. Settings, defaults and startup rules (FR-1114, FR-1118)

**Decision**: Section `Cache`, bound to `CacheOptions` (Application) and `RedisOptions` (Infrastructure), both
validated at start with `ValidateOnStart`, messages naming the key:

| Key | Default | Rule |
|---|---|---|
| `Cache:Enabled` | `false` | boolean |
| `Cache:Provider` | `Redis` | `Redis` or `Memory`; checked only when enabled |
| `Cache:TtlSeconds` | 300 | 1–86400, checked only when enabled |
| `Cache:OperationTimeoutMilliseconds` | 200 | 10–5000, checked only when enabled |
| `Cache:EpochCheckSeconds` | 2 | 1–60, checked only when enabled |
| `Cache:Breaker:FailuresBeforeOpen` | 5 | 1–100, checked only when enabled |
| `Cache:Breaker:OpenSeconds` | 15 | 1–600, checked only when enabled |
| `Cache:Redis:ConnectionString` | none | **secret**; required and parseable when enabled and provider is `Redis`; the message names the key and never repeats the value |

Off (the default) means no other key is read or required, and the service starts exactly as before (FR-1114,
clarification). The spec says the time to live "is missing where the cache is on": it has a default of 300, so
"missing" means an explicit empty value, which is rejected as not a number. `.env.example` and the README turn
the cache on for local development (R109). `appsettings.json` carries `Cache:Enabled=false` and the non-secret
defaults.

**Alternatives**: on by default (rejected in clarification); a separate `Redis` top-level section (the
connection string belongs with the cache that uses it); per-organizer TTL (spec: settings, not per organizer).

## R107. Metrics, logs and readiness (FR-1116, FR-1117, OBS-04, OBS-05)

**Decision**: A meter `Acme.Ticketing.Cache` (added to the OpenTelemetry metrics setup) with four counters:
`cache.hits`, `cache.misses`, `cache.fallbacks` (extra tag `reason`) and `cache.invalidations` (extra tag
`outcome`: `done`, `epoch` when the epoch was raised instead, `failed` when even that failed). All carry
`kind`: `venue`, `ticket-type` or `event`. A list read counts under its kind. No tenant, user, item ID, key or
content in any tag. `contracts/telemetry.md` lists them with the log events.

`CacheHealthCheck` is registered only when the cache is enabled, tagged `ready`, and returns `Degraded` while
the breaker is open and `Healthy` otherwise. It never returns `Unhealthy`, so a lost cache does not make the
service unready (the cache is an optimization, FR-1109). It does not call Redis: it reads the breaker state,
so readiness stays fast and cannot hang on the cache.

**Alternatives**: a readiness check that pings Redis (a cache outage would remove instances from load
balancing, the opposite of FR-1109); no check (the operator learns only from logs); an extra `tenant` tag
(forbidden, FR-1116).

## R108. Writes that do not come through the API (FR-1106, spec edge cases)

**Decision**: Inventory (to be re-verified by a test, below): the only code that adds, changes or removes a
venue, a ticket type or an event is `VenueService`, `EventService`, `TicketTypeService` (through the `Event`
aggregate) and `DevDataSeeder`. Order placing and payment settlement lock rows (`ITicketTypeRepository.LockAsync`,
`IEventRepository.LockAsync`) and read them but write only orders, tickets and payments. The three jobs write
orders and idempotency rows. Check-in writes `check_ins`. None of them changes what a cached read shows;
ticket figures are live (R102).

So the decorators cover every writer except the seeder. `DevDataSeeder` runs at start in Development and
Testing and calls `CacheInvalidator` for the seeded tenant's three scope kinds after it saves, so a Redis that
survived a restart cannot show answers from before the seed.

**Guard**: a unit test fails when a class other than the allow-list (`VenueService`, `EventService`,
`TicketTypeService`, `OrderService`, `OrderSettlement`, `CheckInService`, the check-in query service and the
three jobs' collaborators) takes `IEventRepository`, `IVenueRepository` or `ITicketTypeRepository` as a
constructor dependency. The next writer of these entities has to be added to the list on purpose, and the
review question is "does it invalidate?". The test cannot see a writer that uses `DbContext` directly: the
seeder is the only one today, and the architecture rule that only Infrastructure uses `DbContext` limits where
one could appear.

**Alternatives**: invalidate from an EF `SaveChanges` interceptor (catches every writer, but Infrastructure
would need to know what Application caches, runs inside the transaction before the commit so an invalidation
could precede it, and sees all entity types); flush all scopes at start (cheap, but wasteful on every
deployment).

## R109. Local environment and secrets (FR-1118, FR-1119, SEC-04)

**Decision**: `docker-compose.yml` gains a `redis` service next to `postgres`, started by the same
`docker compose up -d` (Redis is now a selected dependency, `DEL-01`): image pinned by digest like the
PostgreSQL one (the newest stable Redis 8 image at implementation time), `--requirepass ${REDIS_PASSWORD:?…}`,
`--maxmemory 256mb --maxmemory-policy allkeys-lru`, persistence off (`--save "" --appendonly no`, it is a
cache), port bound to `127.0.0.1:${REDIS_PORT:-6379}`, a `redis-cli ping` health check. `.env.example` gains
`REDIS_PASSWORD`, `REDIS_PORT` and the application keys `Cache__Enabled=true`, `Cache__Provider=Redis` and
`Cache__Redis__ConnectionString=` with a placeholder password, in the same way `Payments__ApiKey` is already
documented. The README gets the settings in its configuration table, "switch it off", "see a hit" (metrics or
`redis-cli`), and the user-secrets command for the connection string. `docs/operations/secrets.md` lists
`Cache:Redis:ConnectionString` as the fourth secret setting, with the supply route, rotation (restart; entries
are not secret and can be dropped) and the startup check with its test. `maxmemory-policy allkeys-lru` is safe
because eviction only produces misses, and an evicted scope key only produces a new token (R98, R99).

**Alternatives**: a Compose profile for Redis (the README would need an extra step to get the cache; the spec
wants it "next to the database"); persistence on (a restart could bring back old answers; R101 makes that safe,
but there is no value in keeping a cache).

## R110. Tests (FR-1120, SC-1102 to SC-1107)

**Decision**: By layer:

- **Unit, Application** (counted in coverage): `CachedReader` (hit, miss, TTL passed to the port, single-flight
  with a fake cache and a gate, leader failure, shape mismatch, unreadable value, `Unavailable` falls back and
  counts); the canonical list form and keys (tenant first, list differs by any property); the invalidation
  table, one case per write; the three decorators with a fake `IReadCache` and a substitute inner service (reads
  cached, writes pass through and invalidate in `finally`, exception passes through and still invalidates,
  cancellation still invalidates); live figures composed from fresh counts (SC-1107 at unit level); the
  write-path allow-list of R108; the dependency table check of R99; options validation (off needs nothing).
- **Unit, Infrastructure**: `CircuitBreaker` and `CacheGuard` with `FakeTimeProvider` (opens at N, one probe,
  closes); `CacheEpoch` (refresh interval, distrust, pending bump, restart); `MemoryReadCache` token and expiry.
- **Architecture**: `StackExchange_Redis_is_referenced_only_from_infrastructure` (the follow-up that
  `docs/integrations.md` listed as missing, for this package).
- **Integration** (Testcontainers PostgreSQL + Redis): `CacheHitMissTests` per kind (SC-1101 correctness, body
  identity), `CacheInvalidationTests` per kind and write (create appears in lists, update shows, delete
  disappears, venue rename shows in the event, event delete → ticket types 404; SC-1102, with a second
  `ApiFactory` as the second copy), `CacheTenantIsolationTests` (SC-1103: same IDs, filters and pages for two
  organizers, and the authorization matrix with a warm cache), `CacheOutageTests` (SC-1104, SC-1105: cut the
  link, call every read and write, restore, write during the outage, read), `CacheBurstTests` (SC-1106: 100
  readers), `CacheLiveFiguresTests` (SC-1107: place, pay, cancel, refund and expire an order, then read the
  ticket type), `CacheRaceTests` (a read held between its database load and its store while a write
  completes; FR-1112, using a hook in a test-only repository decorator), `CacheSettingsTests` (bad values stop
  start naming the key; off needs nothing; on and down starts), `CachePerformanceTests` (`Category=Performance`,
  SC-1101).
- **Fault proxy**: `RedisFaultProxy` in the test project is a TCP forwarder with `Cut()`, `Delay(ms)`,
  `BlackHole()` and `Restore()`. Each `ApiFactory` copy can point at its own proxy, which allows the partial
  partition case of R101 and "slower than the limit" (US3.2) without stopping containers. It avoids the port
  change that a restarted container gets.
- **Existing suites in three modes** (FR-1120, SC-1104): the integration `ApiFactory` reads `ACME_TEST_CACHE`
  (`off` default, `redis`, `unreachable`). The reset between tests (Respawn) must (a) ignore the `cache_epoch`
  table, which Respawn would otherwise empty, and (b) flush Redis, because tests reuse IDs. CI runs the
  default job and two more legs (`redis`, `unreachable`) in parallel, so wall time does not triple.

**Alternatives**: stopping and starting the Redis container (the mapped port changes, flaky); one cached
mode only (the spec asks for off, on and stopped); mocking Redis in integration tests (proves nothing about the
script or the token logic).

## R111. How performance and the burst bound are measured (SC-1101, SC-1106)

**Decision**: `CachePerformanceTests` (excluded from CI like SC-503, run locally): seed an organizer with one
event, one venue and one ticket type and a list of each; run 2,000 sequential reads and 20 concurrent clients
each with the cache off and on, with the same data and settings, and compare p95. The test fails below the 40 %
gain for event and venue reads and records the figure for ticket types (R102). The burst test (SC-1106) uses
one copy, a gate on the database call and 100 simultaneous readers, and asserts at most 2 database reads.

**Rationale**: the same harness style as 006's `CheckInPerformanceTests`; a local machine compares
like with like, and an absolute number would not transfer.

## R112. Documentation and ADRs (FR-1121)

**Decision**: Two ADRs: **0024 Read cache as service decorators with scope tokens** (what is cached and why
not the repositories, the key grammar, the invalidation table, compare-and-store, live figures, providers and
the missing first-level cache) and **0025 Failure and recovery of the read cache** (timeout and breaker, the
database epoch, the two stated bounds, the epoch row and its precedent, alternatives). Updated: `docs/integrations.md`
(cache section and table row no longer "proposal", with the repository-versus-service correction),
`docs/architecture.md` (diagram and decisions table), `docs/operations/secrets.md`, README (structure,
configuration table, getting started, switching off, seeing a hit), `docs/compliance-report.md` (`INT-04`
row with result, implementing files and covering tests, summary counts, evidence run), the ADR index, and the
one line in `CLAUDE.md` that says Compose starts PostgreSQL only.

The ADR numbers 0024 and 0025 are the next free ones after 0023.
