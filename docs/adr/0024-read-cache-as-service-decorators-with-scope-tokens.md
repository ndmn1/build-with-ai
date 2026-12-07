# 0024. Read cache as service decorators with scope tokens

- Status: Accepted
- Date: 2026-12-05
- Feature: 011-redis-cache
- Related: R97–R100, R102, R104, R105, R108; INT-04, B04, SEC-06; FR-1101–FR-1108, FR-1112, FR-1113; SC-1101, SC-1102, SC-1106, SC-1107

## Context

Venues, ticket types and events are read far more often than they change, and each read is a database query. `INT-04` asks for a
cache that is tenant-scoped, never shows an answer older than an acknowledged write, and can be switched off. The service runs as
several copies, so a cache inside one process cannot see a write made by another copy.

## Decision

- **What is cached**: the six reads of the three catalog resources (one item and one list page of venues, events and ticket types).
  Nothing else: not orders, payments, tickets or check-ins.
- **Where**: `CachedVenueService`, `CachedEventService` and `CachedTicketTypeService` decorate the application services (not the
  repositories, so the cached answer is the response the API sends and no entity is rebuilt from a cache). The Application
  composition root picks the decorator or the concrete service from `Cache:Enabled`; with the cache off no cache code runs.
- **Port**: `IReadCache` (Application) has a lookup that returns a hit, a miss or "unavailable" together with a token, and a
  store that is refused when the token is no longer current. `RedisReadCache` and `MemoryReadCache` (Infrastructure) implement it;
  `StackExchange.Redis` is referenced only there (architecture test).
- **Key grammar**: an entry is `{tenantId}:{module}:{entity}:{id}` or `…:list:{queryHash}`, a scope is
  `{tenantId}:{module}:scope:{name}:e{epoch}`. The tenant is the first segment of every key, taken from the validated token claim
  like every other tenant-scoped thing (`SEC-06`). The query hash is a SHA-256 over every public property of the list query record,
  found by reflection, so a new filter cannot be left out of the key.
- **Invalidation by replacing a scope token.** A write replaces the token of each affected scope (table in `CacheInvalidator`:
  venues, events and the ticket types of one event). Entries carry the token they were read under, so entries of the old token are
  ignored and expire on their time to live. Nothing is deleted by pattern.
- **Compare-and-store.** A read takes the scope token *before* it reads the database and stores its answer with one Lua script
  that refuses the store when the token changed. An answer read before a write can therefore never be stored as current
  (FR-1112). Readers of one unkept answer on one copy share a single database read (`SingleFlight`, keyed by entry and token).
- **Live figures stay live.** A cached ticket type holds no sold, held or available count; those are read from the order
  repository on every hit and added to the response (FR-1107). Holds end without any request, so no invalidation could keep
  them right.
- **Shape version.** The stored value is `{token}|{shapeVersion}|{json}`; the version is a hash of the record structure, so a
  rollout that changes a response never reads the old shape.
- **Providers.** `Cache:Provider` is `Redis` or `Memory`. Memory is correct for one copy only, warns outside Development and is
  there for runs without Docker and for unit tests. There is no per-process cache in front of Redis.

## Alternatives considered

- **`IDistributedCache` (the `INT-04` example).** No compare-and-set and no place for a token, so FR-1112 cannot be built on it.
- **`HybridCache`.** Adds a first level that cannot see other copies' writes and tag removal we could not prove reaches them; we
  would still need tokens, an epoch and per-kind counts. Single-flight gives the stampede protection.
- **Decorating repositories.** Would cache entities, and the response is built from more than the entity (venue name inside an
  event, live figures).
- **Deleting keys on write.** A list key cannot be enumerated and a read that began before the delete can store its old answer
  after it.
- **Short time to live as the only protection.** Breaks FR-1106 and SC-1102.
- **A first-level in-process cache in front of Redis.** Rejected for the staleness above; the port leaves room for one later with
  a pushed invalidation (feature 012).

## Consequences

- The cache is off by default and the service behaves as before. Turning it on changes no response, only where it comes from.
- A ticket type read still costs one aggregate query, so its gain is lower than for events and venues (reported, not asserted).
- Adding a cached read means one decorator method and one row in the invalidation table; a unit test fails when a response
  record gains a field the cached shape neither carries nor declares live.
- Keys hold tenant and item IDs, so they never appear in logs or metric tags (ADR 0025).
