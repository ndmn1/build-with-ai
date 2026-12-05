# Implementation Plan: Read Cache for Venues, Ticket Types and Events

**Branch**: `011-redis-cache` | **Date**: 2026-12-05 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `specs/011-redis-cache/spec.md`

## Summary

The six reads of FR-1101 (one venue, venue list, one ticket type, ticket type list of an event, one event,
event list) get an optional shared cache. It is added as **decorators over `IVenueService`,
`ITicketTypeService` and `IEventService`**, not over the repositories. Controllers, which run the
permission and organizer checks first, call the decorators (FR-1103). Every write path (locks, version
checks, order placing) reads through repositories and never touches the cache (FR-1108, R97).

Invalidation uses **scope tokens**, not key deletion. Each tenant has one token per cached scope (`venues`,
`events`, and `ticket-types` per event). Every kept answer is stored together with the token that was
current when its read began, and a read accepts an answer only if its token is still current. A write
replaces the token of every scope it can change (one cheap command per scope, however many list keys exist)
and the old answers are orphaned and expire. A read that raced a write cannot store its old answer, because
the store is a compare-and-set on the token (FR-1112, R99, R100).

Recovery after a failed invalidation is guaranteed by a **database-held epoch**: a single-row table that is
part of every token's key. When a copy cannot reach the cache to invalidate, it bumps the epoch in the
database (which just accepted the write), so every kept answer becomes unusable; other copies pick the
epoch up after any cache failure of their own and at least every `EpochCheckSeconds` (FR-1111, R101).

Live figures are never cached: a ticket type answer is cached without sold, held and available, and those
three numbers are read from the database on every request and added (FR-1107, R102). The cache has a
200 ms limit per operation, a circuit breaker, rate-limited warnings and per-kind metrics (R103, R107).
Provider `Redis` (StackExchange.Redis, scripts for the compare-and-set) is the real one, `Memory` is a
single-copy provider for local work and tests, and the default is `Off` (R104, R106). Decisions and
alternatives: [research.md](research.md) (R97–R112).

## Technical Context

**Language/Version**: C# 14 / .NET 10 (LTS), SDK pinned in `global.json` (unchanged)

**Primary Dependencies**: as in 006, plus one package: `StackExchange.Redis`, referenced only by
Infrastructure (central version in `Directory.Packages.props`, lock files updated on purpose in this feature).
Test projects add `Testcontainers.Redis` (same version line as `Testcontainers.PostgreSql`). No Polly: the
breaker is a small class (R103).

**Storage**: PostgreSQL 18 via EF Core 10, one additive migration `AddCacheEpoch` with the one-row table
`cache_epoch` (data-model.md). Redis (pinned image, no persistence) holds kept answers and scope tokens.
The database stays the source of truth for everything.

**Testing**: xUnit v3, NSubstitute, Shouldly, Testcontainers (PostgreSQL and Redis), Respawn, ArchUnitNET,
`FakeTimeProvider`. A small TCP fault proxy in the test project cuts, delays or black-holes the cache link
per service copy (R110). Two `ApiFactory` instances on the same database and Redis stand for two copies. The
new tests are listed in R110. Existing suites run in three modes: cache off (default), on, and unreachable
(SC-1104).

**Target Platform**: Linux container (chiseled, non-root), unchanged. One new outbound TCP connection (Redis).

**Project Type**: Web service (REST API), single backend solution

**Performance Goals**: SC-1101: warm read of one event or venue at least 40 % faster at p95 than the
uncached read (local `Category=Performance` test); a ticket type read is measured and reported, expected lower. SC-1106: 100 simultaneous reads of one unkept
answer cause at most 2 database reads on one copy (1 in the normal case, R100).

**Constraints**: 0 build warnings. No endpoint, field, status code, header or error type changes. The tenant
comes only from the token, and every key starts with it. A cache failure never produces an error, a
different status code or a refused write. Cache operations never wait longer than `Cache:OperationTimeoutMilliseconds`
(default 200 ms). Metric labels never hold tenant, user, item ID or content. Logs never hold cached content or
the connection string. Off by default, and off means "as before this feature" (FR-1114).

**Scale/Scope**: 0 new endpoints, 3 decorators, 1 port (`IReadCache`) with 3 providers (Off is the absence of
decorators), 1 settings section (`Cache`), 1 meter, 1 readiness check, 1 migration, 1 new package, 2 ADRs.
`INT-04` goes from `Deferred` to `Pass` in the compliance report.

No `NEEDS CLARIFICATION` remains. All open choices are resolved in [research.md](research.md).

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Principle | How this plan complies | Status |
|---|---|---|
| **I. Clean Architecture & One Composition Root** | The port `IReadCache`, the key and scope types, `CachedReader`, the three decorators, `CacheOptions` and `CacheTelemetry` are in Application (`Application/Caching`), so they count toward the 80 % gate and are unit-tested with a fake cache. Redis, the memory provider, the breaker, the epoch store, the health check and the `cache_epoch` EF configuration are in Infrastructure (`Infrastructure/Caching`). Domain is untouched. Registration goes through `AddApplication()` (options, decorators) and `AddInfrastructure()` (provider), so `Program.cs` is unchanged (`CB-03`). The cached shape of a ticket type maps to and from the response with a Mapperly mapper (`A03`). Cached answers are the existing response records: no entity is ever cached or returned (`API-08`). A new architecture test keeps `StackExchange.Redis` in Infrastructure, closing the gap `docs/integrations.md` names (`TST-05`). | ✅ |
| **II. Tenant Isolation (NON-NEGOTIABLE)** | The tenant is read from `ITenantContext` (token claim) inside the decorator, never from a header or body. Every entry key and scope key starts with the tenant ID (R98), so two organizers can never share a key, and a key is built from the tenant and the request only after the permission check. Scope tokens are per tenant, so one tenant's write never touches another's answers. The one cross-tenant element is the global `cache_epoch` counter: it holds no tenant data, only a number that makes all tokens unusable (Complexity Tracking). `TST-04`: the existing authorization matrix is re-run with a warm cache (a foreign ID is still 404, a missing permission still 403), and `CacheTenantIsolationTests` covers SC-1103 with two organizers using the same IDs, filters and pages. | ✅ |
| **III. Secure by Default** | No new endpoint. Every cached read still sits behind the same `[Authorize]` policy and active-organizer check, which run before the decorator (FR-1103). The Redis connection string is a secret: user secrets or `.env` locally, a secret store when deployed, never `appsettings*.json`, never logged, never in an error message; it joins `docs/operations/secrets.md` and its startup check (`SEC-04`, `CB-05`). Redis in Compose needs a password and is bound to localhost. Cached content is venue, ticket type and event data only: no payment data, personal data of attendees or credentials (FR-1102). CI secret and package scans stay in place (`SEC-08`). | ✅ |
| **IV. Audit Trail & Data Integrity** | Writes, audit rows and versions are untouched: the decorators call the inner services and invalidate afterwards, and no write path reads from the cache (FR-1108). The cached answer carries the current version, so `If-Match`/version checks keep working (`API07`, `DAT-04`). `cache_epoch` is infrastructure bookkeeping like `JobLease`: primary key, `CHECK (id = 1)`, NOT NULL, in the mapping and the migration (`DAT-05`). It is not a domain entity and gets no audit row (Complexity Tracking). The migration is additive and not auto-applied in Production (`DAT-03`). The dev seeder invalidates what it changes (R108). | ✅ |
| **V. Uniform API Contract** | Nothing visible changes: same routes, envelope, ProblemDetails, status codes, headers, pagination and filters (FR-1101, spec Assumptions). A hit returns the same bytes as a miss, which a test asserts for each of the six reads. No cache-control headers are added. OpenAPI is unchanged, which a snapshot test confirms. | ✅ |
| **VI. Observable & Resilient Operations** | The cache is behind one Application interface with an explicit TTL on every entry, tenant-first keys of the form `{tenant}:{module}:{entity}:{id}` plus the scope token, and invalidation on every write (`INT-04`, R98, R99). Logging only through `ILogger<T>` with source-generated messages and a rate limit (`OBS-01`, R103). Metrics `cache.hits`, `cache.misses`, `cache.fallbacks` and `cache.invalidations` on the meter `Acme.Ticketing.Cache`, tagged by `kind` (and `reason`), exported through the existing OpenTelemetry setup (`OBS-05`, R107). A readiness check reports `Degraded` (never `Unhealthy`) when the breaker is open, so a lost cache does not make the service unready (`OBS-04`). Every async call forwards the `CancellationToken`, apart from invalidation after a write, which deliberately ignores the caller's cancellation so that a cancelled request cannot leave stale answers (R99). The Redis client is reached through a typed adapter with timeout, breaker and a fake for tests, following `INT-03`'s pattern. | ✅ |
| **VII. Verified Quality & Delivery** | Typed `Cache` options validated at start, naming the setting; nothing but `Enabled` is required while the cache is off (`CB-04`, R106). One package added centrally and locked, in Infrastructure only (`CB-08`). Format and 0 warnings (`CB-06`, `CB-07`). Application logic is unit-tested, so Domain + Application coverage stays at or above 80 % (`TST-01`, `TST-02`). Integration tests on Testcontainers cover each kind, two copies, outage and recovery (`TST-03`). README, `docs/architecture.md`, `docs/integrations.md`, `docs/operations/secrets.md`, ADRs 0024–0025 and the compliance report are updated (`DEL-05`, `OPS-04`). Compose starts Redis next to PostgreSQL, with `.env.example` updated (`DEL-01`, `CB-05`). | ✅ |
| **VIII. Frontend Apps** | N/A: backend-only feature. The organizer portal (008) and storefront (009) get faster reads without a contract change, so their generated client does not change. | N/A |
| **Stack table** | `B04` In-memory + Redis: the Redis adapter and the in-memory adapter are both delivered behind one interface. A per-process first-level cache in front of Redis is not (it cannot meet FR-1106 across copies, R104), and is named as the extension point. Modules `A02`, EF Core and PostgreSQL `D01`–`D03`, settings and secrets `DEV02`, `SEC03`, observability `O01`–`O03`, Testcontainers `T03`. | ✅ with note |
| **Phase 2 / 3 deferrals** | `INT-05` and `SEC-03` untouched. Messaging and real-time (feature 012, `INT-02`, `INT-07`) can later call the same `IReadCache` invalidation or add a cross-copy push to a first-level cache without changing the decorators. `OPS-01` to `OPS-03`: Redis sizing, eviction and high availability stay with the deployment, and the service is safe whatever the cache does (spec Assumptions). | ✅ |

**Gate result (pre-research)**: PASS against constitution v1.2.0. No source of truth disagrees with the plan:
`B04` and `INT-04` are met, with the one note above. The decision to decorate services rather than
repositories differs from the wording of `docs/integrations.md`, which says to decorate repository reads;
that document is updated as part of FR-1121 and the reason is in R97.

**Gate result (post-design re-check)**: PASS. [data-model.md](data-model.md) keeps `TenantId` out of every
cached payload (the tenant is only in the key), and [contracts/](contracts/) fix the port's failure
contract, the settings and their startup rules, and the metric and log vocabulary. Two guarantees are
weaker than the spec's wording in narrow cases, recorded in R101 and surfaced to the user rather than
hidden: another copy can lag a failed invalidation by up to `EpochCheckSeconds` when it never saw the
failure itself, and a process that dies between a commit and its invalidation leaves answers that live
until their TTL.

## Checklist items exercised by this feature

| Area | Items | Evidence added | Status change |
|---|---|---|---|
| Integrations | INT-04 | Port, Redis and memory adapters, decorators, TTL on every entry, tenant-first keys, invalidation on every write; update-invalidates tests for the three kinds | Deferred → Pass |
| Security | SEC-06 | Tenant-first keys and per-tenant scope tokens; `CacheTenantIsolationTests` | evidence |
| Security | SEC-04 | Redis connection string joins the secret settings; startup check and test | evidence |
| Observability | OBS-04, OBS-05 | Degraded-only readiness check; four counters per kind | evidence |
| Observability | OBS-02 | Rate-limited warnings with correlation ID, no content, no secret | evidence |
| Architecture | CB-02, CB-03, TST-05 | Interface in Application, one `Add<Layer>()` each, Redis package only in Infrastructure | evidence |
| Testing | TST-02, TST-04 | Coverage gate with the new Application code; matrix re-run with a warm cache | evidence |
| Delivery / Ops | CB-04, DEL-01, DEL-05, OPS-04 | Validated options; Redis in Compose; README, ADRs 0024–0025, report | evidence |

## Project Structure

### Documentation (this feature)

```text
specs/011-redis-cache/
├── spec.md
├── plan.md                        # This file
├── research.md                    # Phase 0 decisions (R97–R112)
├── data-model.md                  # Cache vocabulary, keys, scopes, cached shapes, epoch table, settings
├── quickstart.md                  # Run it, see a hit, break it, recover
├── contracts/
│   ├── cache-port.md              # IReadCache contract, failure rules, invalidation table
│   ├── settings.md                # Cache:* settings, defaults, startup rules, secret handling
│   └── telemetry.md               # Meter, counters, tags, log events, health check
├── checklists/requirements.md
└── tasks.md                       # Phase 2 output (/speckit-tasks, not created here)
```

### Source Code (repository root)

```text
backend/src/Acme.Ticketing.Application/
├── Caching/                              # new
│   ├── IReadCache.cs                     # the port; CacheLookup, CacheLookupStatus, FallbackReason
│   ├── CacheKeys.cs                      # CacheKind, CacheScope, CacheEntryKey; key and canonical list form
│   ├── CacheOptions.cs                   # section Cache + validator (nothing required while off)
│   ├── CachedReader.cs                   # lookup → decode → load → single-flight → compare-and-store
│   ├── CacheInvalidator.cs               # write → scopes table; never throws; ignores caller cancellation
│   ├── CacheTelemetry.cs                 # meter Acme.Ticketing.Cache and its counters
│   ├── ShapeVersion.cs                   # hash of a response type's structure (FR-1113)
│   ├── CachedVenueService.cs             # IVenueService decorator
│   ├── CachedEventService.cs             # IEventService decorator
│   ├── CachedTicketTypeService.cs        # ITicketTypeService decorator (fields cached, figures live)
│   ├── CachedTicketType.cs               # cached shape without sold/held/available
│   └── CachedTicketTypeMapper.cs         # Mapperly: response ↔ cached shape
├── Venues/VenueService.cs                # unchanged
├── Events/EventService.cs                # unchanged
├── TicketTypes/TicketTypeService.cs      # unchanged
└── DependencyInjection.cs                # registers concrete services + decorator factories + options

backend/src/Acme.Ticketing.Infrastructure/
├── Caching/                              # new
│   ├── RedisReadCache.cs                 # IReadCache over StackExchange.Redis, scripts, guard, epoch
│   ├── RedisScripts.cs                   # compare-and-store script text
│   ├── MemoryReadCache.cs                # single-copy provider, same token semantics
│   ├── CacheGuard.cs                     # per-call timeout, breaker, rate-limited warning
│   ├── CircuitBreaker.cs                 # consecutive failures → open for a period → one probe
│   ├── CacheEpoch.cs                     # ICacheEpoch: cached read, refresh on distrust, bump, pending bump
│   ├── EfCacheEpochStore.cs              # the cache_epoch row through a scope
│   ├── RedisOptions.cs                   # Cache:Redis:ConnectionString (secret) + validator
│   ├── CacheHealthCheck.cs               # Degraded when the breaker is open
│   ├── CacheLog.cs                       # source-generated log messages
│   └── CachingServiceCollectionExtensions.cs   # AddReadCache(configuration), called from AddInfrastructure
├── Persistence/Configurations/CacheEpochConfiguration.cs
├── Persistence/Migrations/…AddCacheEpoch.cs
├── Persistence/Seeding/DevDataSeeder.cs  # invalidates the seeded tenant's scopes after saving
└── DependencyInjection.cs                # one added line: AddReadCache

backend/src/Acme.Ticketing.Api/appsettings.json   # "Cache": { "Enabled": false } and the defaults
backend/Directory.Packages.props                  # StackExchange.Redis, Testcontainers.Redis; lock files

backend/tests/
├── Acme.Ticketing.UnitTests/Caching/             # CachedReader, decorators, keys, canonical form, invalidator, write-path allow-list
├── Acme.Ticketing.UnitTests/Infrastructure/Caching/   # breaker, epoch, memory provider (FakeTimeProvider)
├── Acme.Ticketing.ArchitectureTests/             # StackExchange.Redis only in Infrastructure
└── Acme.Ticketing.IntegrationTests/Caching/      # per kind, tenant isolation, two copies, outage and recovery, burst, live figures, performance

docker-compose.yml, .env.example                  # redis service, password, port, app settings
docs/ (adr 0024, 0025, integrations, architecture, operations/secrets, compliance-report), README.md, CLAUDE.md (one line)
```

**Structure Decision**: The existing four-project backend. The cache logic that decides what is cached,
when it is invalid and how a read falls back is plain C# in Application against one port, so it is
unit-tested and counted in coverage. Everything that knows about Redis, sockets, timeouts, the breaker or
the database epoch is in Infrastructure. No project is added.

## Complexity Tracking

| Violation / exception | Why Needed | Simpler Alternative Rejected Because |
|---|---|---|
| A database table `cache_epoch` that is not a domain entity (no UUID v7, stamps, tenant, audit) | FR-1111 needs a place that survives a cache outage and a service restart and that every copy can read. Only the database qualifies. The row is a counter that makes kept answers unusable. `JobLease` and the idempotency claim row are the existing precedents for Infrastructure-only rows | Flushing the cache on a failed invalidation fails when the cache is what failed. A per-process pending list is lost on restart and unknown to other copies. A transactional outbox needs a table too, plus a worker, and still leaves reads unguarded (R101) |
| The epoch is global, not per tenant (principle II: tenant-scoped) | It carries no tenant data. Making it per tenant means every copy polls a row per tenant | A failed invalidation is rare, and a global bump only costs warm answers, never correctness |
| Lua scripts in the Redis adapter | The compare-and-store of FR-1112 must be atomic: check the token, then write the answer | `WATCH`/`MULTI` costs more round trips and still needs retry logic; a plain `SET` loses the race guarantee |
| A hand-written circuit breaker (about 60 lines) in Infrastructure | FR-1110 needs consecutive-failure counting with a probe, for one dependency, with `FakeTimeProvider` tests | Polly brings a pipeline for one use, and the architecture test confines Polly to HTTP clients; a hand-written breaker is easier to read and test here |
| An `ITicketTypeService` decorator that reads order counts itself | FR-1107 says live figures are read at request time, so a hit must still add them | Caching the whole response serves old figures; moving the figures out of the service means changing a feature 003/004 contract |
| `Memory` provider next to `Redis` | `B04` says in-memory + Redis. It gives local runs without Docker and gives tests a fast real implementation of the port | Dropping it leaves half of `B04` undelivered without a decision; it is single-copy only, logged at start, and documented |
