---

description: "Task list for feature 011: Read Cache for Venues, Ticket Types and Events"
---

# Tasks: Read Cache for Venues, Ticket Types and Events

**Input**: Design documents from `specs/011-redis-cache/`

**Prerequisites**: [plan.md](plan.md), [spec.md](spec.md), [research.md](research.md), [data-model.md](data-model.md), [contracts/](contracts/), [quickstart.md](quickstart.md)

**Tests**: Required. The spec (FR-1120, SC-1101–SC-1109) and the constitution (principle VII: `TST-01`–`TST-05`) require unit, integration and architecture checks for every acceptance scenario, three suite modes (cache off, on, unreachable), a burst test, a race test, an outage and recovery test, a tenant-isolation test, a local performance test, and Domain + Application line coverage ≥ 80 %. Within each story, write the tests first and confirm they fail before implementing.

**Organization**: Tasks are grouped by user story so each story is its own verifiable increment. All of US1–US3 are P1, US4 is P2. The port, keys, reader, invalidator, options, telemetry vocabulary, the in-memory provider and the test helpers (cache modes, fake, fault proxy) are built once in Foundational. US1 delivers the read path (Redis adapter, three decorators, live ticket figures). US2 adds invalidation on every write path on top of it. US3 adds the failure guard, breaker, database epoch and its migration. US4 adds the operator surface (readiness, secret handling, Compose, README).

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependency on an incomplete task)
- **[Story]**: The user story the task belongs to (US1–US4 from spec.md)
- Field constraints are cited as `data-model.md` `Entity.field`; keys, scopes and the stored value as data-model.md and research R98–R100; the port's rules as `contracts/cache-port.md`; settings as `contracts/settings.md`; metrics, logs and readiness as `contracts/telemetry.md`; decisions as research R97–R112. The cited document is canonical; tasks state only what they add.

## Path Conventions

> **Layout:** paths such as `src/...`, `tests/...` are relative to `backend/`. Paths starting with `docs/`, `specs/`, `README.md`, `docker-compose.yml` or `.env.example` are relative to the repository root (constitution v1.1.1).

Four Clean Architecture projects `src/Acme.Ticketing.{Domain,Application,Infrastructure,Api}/` and three test projects `tests/Acme.Ticketing.{UnitTests,IntegrationTests,ArchitectureTests}/`, unchanged. `Acme.Ticketing.UnitTests` references only Domain and Application, so **tests of Infrastructure classes (breaker, guard, epoch, memory provider, Redis adapter, health check) live in `tests/Acme.Ticketing.IntegrationTests/Caching/`**, not in a `UnitTests/Infrastructure` folder as plan.md's tree lists. Application tests live in `tests/Acme.Ticketing.UnitTests/Application/Caching/` (plan.md says `UnitTests/Caching/`; this follows the existing `Application/<Area>/` layout). The `Event`, `Venue` and `TicketType` aggregates and the three service interfaces are not changed. Domain is untouched.

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Confirm the starting point and add the two packages.

- [X] T001 Confirm the baseline before any change: from `backend/` run `dotnet restore --locked-mode`, `dotnet format --verify-no-changes`, `dotnet build -c Release` (0 warnings) and `dotnet test -c Release --filter "Category!=Performance"`; note the test counts (668 unit, 10 architecture, 1149 integration) for the final report
- [X] T002 Add `StackExchange.Redis` (referenced only by `src/Acme.Ticketing.Infrastructure/Acme.Ticketing.Infrastructure.csproj`) and `Testcontainers.Redis` (referenced only by `tests/Acme.Ticketing.IntegrationTests/Acme.Ticketing.IntegrationTests.csproj`, same version line as `Testcontainers.PostgreSql`) with central versions in `Directory.Packages.props`; regenerate the lock files with `dotnet restore --force-evaluate` on purpose and check that only these two packages and their dependencies were added (plan.md "Technical Context", `CB-08`). Then `dotnet restore --locked-mode` and `dotnet build -c Release` must pass

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: The port and its vocabulary, keys and canonical list form, shape version, options, telemetry, reader (single-flight, compare-and-store use), invalidation table, in-memory provider, and the test helpers every story uses.

**⚠️ CRITICAL**: No user story work can begin until this phase is complete.

### Tests for the foundation ⚠️ write first, confirm they fail

- [X] T003 [P] Write `CacheKeysTests` in `tests/Acme.Ticketing.UnitTests/Application/Caching/CacheKeysTests.cs`: the entry key is `{tenantId}:{module}:{entity}:{id}` or `…:list:{queryHash}` with the tenant ID first and in literal braces; the scope key is `{tenantId}:{module}:scope:{name}:e{epoch}`; the canonical list form covers every public property of `ListEventsQuery`, `ListVenuesQuery` and `ListTicketTypesQuery` sorted by name (null empty, `O` UTC dates, invariant numbers and booleans) and two queries differing in any single property get different hashes (a reflection loop over each property); the hash is 43 base64url characters; two tenants with the same ID and query get different keys (data-model.md "Cache vocabulary", research R98, FR-1105)
- [X] T004 [P] Write `ShapeVersionTests` in `tests/Acme.Ticketing.UnitTests/Application/Caching/ShapeVersionTests.cs`: the version is stable across calls, differs when a property is added, removed, renamed or retyped on a sample record (including a nested record), and contains no `|` (research R105, FR-1113)
- [X] T005 [P] Write `CacheOptionsValidatorTests` in `tests/Acme.Ticketing.UnitTests/Application/Caching/CacheOptionsValidatorTests.cs`: with `Cache:Enabled` false nothing else is read or required; with it true the defaults (300 / 200 / 2 / 5 / 15, provider `Redis`) are valid; each of `Cache:TtlSeconds` (1–86400), `Cache:OperationTimeoutMilliseconds` (10–5000), `Cache:EpochCheckSeconds` (1–60), `Cache:Breaker:FailuresBeforeOpen` (1–100) and `Cache:Breaker:OpenSeconds` (1–600) fails just outside its range, for an empty value and for `abc`, with a message naming the full key; `Cache:Provider` outside `Redis`, `Memory` names `Cache:Provider` (`contracts/settings.md`, research R106, `CB-04`)
- [X] T006 [P] Write `CachedReaderTests` in `tests/Acme.Ticketing.UnitTests/Application/Caching/CachedReaderTests.cs` against a fake `IReadCache` (T013): a hit decodes and returns without calling the loader; a miss calls the loader once and stores under the looked-up token with the configured TTL (never zero); `Unavailable` loads from the loader, counts a fallback with its reason and still tries to store; a wrong shape version, a value that does not split, a JSON `null` and an undecodable value are fallbacks `shape-mismatch` or `unreadable` and are replaced; loader exceptions (`NotFoundException`, validation, conflict) pass through and store nothing; single-flight: 100 concurrent calls for one key and token run the loader once (a gate), a call after the token changed starts its own load, a failed or cancelled leader makes each waiter run its own load (at most 2 loader calls when the leader fails); a caller's cancellation is rethrown (research R100, FR-1110, FR-1112, FR-1113)
- [X] T007 [P] Write `CacheInvalidatorTests` in `tests/Acme.Ticketing.UnitTests/Application/Caching/CacheInvalidatorTests.cs`: `ScopesFor` has one case per row of the invalidation table in `contracts/cache-port.md` (venue create → `venues`; venue update and delete → `venues`, `events`; event create and update → `events`; event delete → `events`, `ticket-types:{eventId}`; ticket type create, update, delete → `ticket-types:{eventId}`; seeder → `venues`, `events` and each seeded event's `ticket-types`); `InvalidateAsync` never throws, ignores the caller's cancellation token, counts `cache.invalidations` per affected kind with the outcome of the result (`done`, `epoch`, `failed`); a dependency check reads the properties of `VenueResponse`, `EventResponse` and `TicketTypeResponse` and fails when one gains a property that is not in a reviewed list, so a new cross-scope field needs a table review (research R99)
- [X] T008 [P] Write `WritePathAllowListTests` in `tests/Acme.Ticketing.UnitTests/Application/Caching/WritePathAllowListTests.cs`: every Application class that takes `IEventRepository`, `IVenueRepository` or `ITicketTypeRepository` as a constructor dependency is in the allow-list of research R108 (`VenueService`, `EventService`, `TicketTypeService`, `OrderService`, `OrderSettlement`, `CheckInService`, the check-in query service and the three jobs' collaborators; check the real names against the code); the failure message asks "does the new writer invalidate?" (FR-1106, research R108)
- [X] T009 [P] Write `MemoryReadCacheTests` in `tests/Acme.Ticketing.IntegrationTests/Caching/MemoryReadCacheTests.cs` with `FakeTimeProvider`: a lookup on a missing scope returns `Miss` with a fresh token; store with the current token keeps the answer and a following lookup is a `Hit`; store with a replaced token returns false and keeps nothing; invalidation replaces tokens and makes older answers a `Miss`; entries expire after the TTL; two tenants never share an entry; a store with a zero TTL is refused (`contracts/cache-port.md` rules 3–5, 7)

### Implementation for the foundation

- [X] T010 [P] Add the vocabulary in `src/Acme.Ticketing.Application/Caching/`: `IReadCache.cs` (the port exactly as in `contracts/cache-port.md`, plus `CacheLookup`, `CacheLookupStatus`, `FallbackReason`, `InvalidationResult`) and `CacheKeys.cs` (`CacheKind`, `CacheScope`, `CacheEntryKey`, the key builders and the canonical list form with its SHA-256 base64url hash, as in data-model.md "Cache vocabulary"). Make T003 pass
- [X] T011 [P] Add `src/Acme.Ticketing.Application/Caching/ShapeVersion.cs` (short SHA-256 of a type's structure, recursive over records and collections, computed once per type) and `src/Acme.Ticketing.Application/Caching/CacheOptions.cs` (section `Cache`, nested `Breaker`, defaults and ranges of `contracts/settings.md`, validator that checks nothing but `Enabled` while off, messages naming the full key and never a value). Register the options as validated at startup in `src/Acme.Ticketing.Application/DependencyInjection.cs`. Make T004 and T005 pass
- [X] T012 [P] Add `src/Acme.Ticketing.Application/Caching/CacheTelemetry.cs`: the meter `Acme.Ticketing.Cache` (`MeterName` constant) with the counters `cache.hits`, `cache.misses`, `cache.fallbacks` and `cache.invalidations` and the tag vocabulary of `contracts/telemetry.md`; no method accepts a tenant, user, item ID, key or content (research R107, FR-1116)
- [X] T013 [P] Add the test fake `tests/Acme.Ticketing.UnitTests/Application/Caching/FakeReadCache.cs`: a dictionary implementing `IReadCache` with the token rules, that can be told to return `Unavailable` with a reason, delay, lose a scope token, or fail invalidation (`contracts/cache-port.md` "Test fake")
- [X] T014 Add `src/Acme.Ticketing.Application/Caching/CachedReader.cs`: lookup → decode → load → per-process single-flight keyed by `(entryKey, token)` → compare-and-store with the looked-up token and `Cache:TtlSeconds`; counts one hit, miss or fallback per read; falls back on unreadable or other-shape values; rethrows only the caller's cancellation (research R100, R105, FR-1109, FR-1113). Make T006 pass
- [X] T015 Add `src/Acme.Ticketing.Application/Caching/CacheInvalidator.cs`: `ScopesFor` for each write (the single table of `contracts/cache-port.md`), `InvalidateAsync` with its own cancellation (not the caller's), never throwing, counting invalidations. Make T007 pass. Then make T008 pass by recording any writer the allow-list test finds (only after checking it is not a real writer that needs to invalidate)
- [X] T016 Add `src/Acme.Ticketing.Infrastructure/Caching/MemoryReadCache.cs`: a `ConcurrentDictionary` with the same token and expiry rules using `TimeProvider`, correct for one copy only (research R104). Make T009 pass
- [X] T017 Extend the integration test helpers: in `tests/Acme.Ticketing.IntegrationTests/Infrastructure/ApiFactory.cs` and `PostgresFixture.cs` add a shared Redis container (`Testcontainers.Redis`, pinned like PostgreSQL) and the mode variable `ACME_TEST_CACHE` (`off` default, `redis`, `unreachable`; an unreachable mode points the connection at a closed port); allow a test to create its own factory with its own cache settings and own fault proxy (a second factory on the same database and Redis is "a second copy"); make the Respawn reset ignore the `cache_epoch` table and flush Redis between tests because tests reuse IDs (research R110)
- [X] T018 [P] Add `tests/Acme.Ticketing.IntegrationTests/Infrastructure/RedisFaultProxy.cs`: a TCP forwarder in front of the Redis container with `Cut()`, `Delay(ms)`, `BlackHole()` and `Restore()`, usable per `ApiFactory` copy (research R110). Add a short self-test `RedisFaultProxyTests` in `tests/Acme.Ticketing.IntegrationTests/Caching/RedisFaultProxyTests.cs`

**Checkpoint**: foundation ready. User story phases can begin.

---

## Phase 3: User Story 1 - Repeated reads are served from the cache (Priority: P1) 🎯 MVP

**Goal**: The six reads are answered from a shared cache when an answer is kept, with the same content, status and shape as without it; answers are kept per organizer; permission checks come first; ticket type live figures stay live.

**Independent Test**: With the cache on, read the same event, venue and ticket type and each list twice: identical bodies, first a miss and second a hit, one database query; organizer B cannot read A's item; changing filter, sort or page gives a separate answer.

### Tests for User Story 1 ⚠️ write first, confirm they fail

- [X] T019 [P] [US1] Write `CachedVenueServiceTests` and `CachedEventServiceTests` in `tests/Acme.Ticketing.UnitTests/Application/Caching/CachedVenueServiceTests.cs` and `CachedEventServiceTests.cs` with `FakeReadCache` and a substitute inner service: a read is served by the reader (second call does not reach the inner service); one item and list use the keys of `CacheKeys` from the tenant of `ITenantContext`, never from a request value; a list with a different filter, sort or page is a separate key; inner exceptions pass through and nothing is stored; writes are delegated unchanged (invalidation is added in US2) (FR-1101, FR-1102, FR-1105)
- [X] T020 [P] [US1] Write `CachedTicketTypeServiceTests` and `CachedTicketTypeMapperTests` in `tests/Acme.Ticketing.UnitTests/Application/Caching/`: a hit builds the response from the cached fields plus fresh counts from `IOrderRepository.GetTicketCountsAsync` (changing the counts between two hits changes sold, held and available and nothing else); a miss returns the inner answer and stores it with the three figures stripped; a list stores items, page, size, total and `TicketsOffered` and rebuilds `PagedResult<TicketTypeResponse>` with `Extra` `ticketsOffered` (`TicketTypeService.TicketsOfferedMetaKey`) using one counts call for the page's IDs; a mapper test fails when `TicketTypeResponse` gains a property that `CachedTicketType` neither carries nor declares live (data-model.md `CachedTicketType`, `CachedTicketTypePage.TicketsOffered`, research R102, FR-1107)
- [X] T021 [P] [US1] Write `RedisReadCacheTests` in `tests/Acme.Ticketing.IntegrationTests/Caching/RedisReadCacheTests.cs` against the Redis container: the same cases as `MemoryReadCacheTests` (T009), keys start with the tenant ID in braces, the stored value is `{token}|{shapeVersion}|{json}`, every entry has a TTL, and the compare-and-store script refuses a store under a replaced token and creates a missing scope key (`contracts/cache-port.md` rules 3–5, research R100)
- [X] T022 [P] [US1] Write `CacheHitMissTests` in `tests/Acme.Ticketing.IntegrationTests/Caching/CacheHitMissTests.cs`: for each of the six reads, the second read has the same bytes as the first (dates, decimal scale such as `10.50`, nullables, the venue inside an event), the first counts a miss and the second a hit, and the database is queried once; a different filter, sort or page is a separate answer; after the TTL passes (`FakeTimeProvider` or a 1-second TTL factory) the next read is a miss; a second `ApiFactory` copy answers the next read from the cache (spec US1 scenarios 1, 3, 4, 5, FR-1101)
- [X] T023 [P] [US1] Write `CacheTenantIsolationTests` in `tests/Acme.Ticketing.IntegrationTests/Caching/CacheTenantIsolationTests.cs`: two organizers with the same IDs, filters and pages each receive only their own data for all six reads and a foreign ID is the same 404 as with the cache off (SC-1103); re-run the authorization matrix with a warm cache: a missing permission is still 403 and a suspended organizer still refused, and nothing from the cache is returned (FR-1103, `TST-04`, `SEC-06`)
- [X] T024 [P] [US1] Write `CacheLiveFiguresTests` in `tests/Acme.Ticketing.IntegrationTests/Caching/CacheLiveFiguresTests.cs`: read a ticket type (cached), then place, pay, cancel, refund and let a hold expire in turn, reading the item and the list after each step as a hit: sold, held and available are correct every time (SC-1107, FR-1107)
- [X] T025 [P] [US1] Write `CacheBurstTests` in `tests/Acme.Ticketing.IntegrationTests/Caching/CacheBurstTests.cs`: one copy, a gate on the database call and 100 simultaneous reads of one unkept answer cause at most 2 database reads (1 in the normal case) (SC-1106, research R100, R111)

### Implementation for User Story 1

- [X] T026 [US1] Add `src/Acme.Ticketing.Infrastructure/Caching/RedisScripts.cs` and `src/Acme.Ticketing.Infrastructure/Caching/RedisReadCache.cs`: `IReadCache` over StackExchange.Redis with `MGET {scopeKey} {entryKey}` for lookup, the one Lua compare-and-store script (create the scope key if missing, `SET … EX ttl` only if the token matches, refresh the scope key's 7-day expiry, return 0 otherwise) and `SET` for invalidation; the connection uses `AbortOnConnectFail=false` and the operation limit as its timeouts; no payload is read or logged; the epoch in the scope key name starts as a constant 0 here and is made real in US3. Make T021 pass
- [X] T027 [P] [US1] Add `src/Acme.Ticketing.Application/Caching/CachedTicketType.cs` (the properties of data-model.md `CachedTicketType`) and `src/Acme.Ticketing.Application/Caching/CachedTicketTypePage.cs` (data-model.md `CachedTicketTypePage.TicketsOffered` and the page fields) and `CachedTicketTypeMapper.cs` (Mapperly, response → cached shape dropping `TicketsSold`, `TicketsHeld` and `TicketsAvailable`, cached shape plus `TicketCounts` → response, as `A03` requires). Make the mapper tests of T020 pass
- [X] T028 [US1] Add `src/Acme.Ticketing.Application/Caching/CachedVenueService.cs` and `src/Acme.Ticketing.Application/Caching/CachedEventService.cs`: decorators implementing `IVenueService` and `IEventService`; the two reads of each go through `CachedReader` with keys from the tenant context and the request; writes delegate to the inner service (US2 adds invalidation). Make T019 pass
- [X] T029 [US1] Add `src/Acme.Ticketing.Application/Caching/CachedTicketTypeService.cs`: decorator implementing `ITicketTypeService`; fields come from the cache and the three live figures from `IOrderRepository.GetTicketCountsAsync` at request time on a hit; a miss returns the inner answer and stores the stripped one; the event-exists check on a miss stays in the inner service. Make T020 pass
- [X] T030 [US1] Wire the services in `src/Acme.Ticketing.Application/DependencyInjection.cs` (the three concrete services registered as themselves; when `Cache:Enabled` is true the interfaces resolve to the decorators through factories, otherwise to the concrete services, so off is exactly the code that ran before) and add `src/Acme.Ticketing.Infrastructure/Caching/CachingServiceCollectionExtensions.cs` with `AddReadCache(configuration)` (provider `Redis` → `RedisReadCache` and its multiplexer, `Memory` → `MemoryReadCache`, off → nothing registered), called by one added line in `src/Acme.Ticketing.Infrastructure/DependencyInjection.cs` (`CB-03`; `Program.cs` unchanged). Make T022, T023, T024 and T025 pass
- [X] T031 [P] [US1] Write `CachePerformanceTests` in `tests/Acme.Ticketing.IntegrationTests/Performance/CachePerformanceTests.cs` (`Category=Performance`, local only): seed one organizer with an event, a venue, a ticket type and a list of each; run 2 000 sequential reads and 20 concurrent clients with the cache off and on and compare p95; assert at least 40 % gain for event and venue reads and record the figure for ticket types, which is expected to be lower and is reported, not asserted (SC-1101, research R102, R111)

**Checkpoint**: US1 is verifiable on its own: warm reads are served from the cache, per organizer, with live figures still live.

---

## Phase 4: User Story 2 - What was just saved is what is read next (Priority: P1)

**Goal**: After any write is acknowledged, every read from every copy shows the new state; a read that raced a write cannot keep its old answer; writes by the seeder invalidate too.

**Independent Test**: Read an event, update it, read from the same and from a second copy: new title and new version. Repeat for create (appears in lists) and delete (gone from lists and reads) of each kind, and for a venue rename shown in an event.

### Tests for User Story 2 ⚠️ write first, confirm they fail

- [X] T032 [P] [US2] Extend the three decorator unit tests in `tests/Acme.Ticketing.UnitTests/Application/Caching/` (`CachedVenueServiceTests`, `CachedEventServiceTests`, `CachedTicketTypeServiceTests`): every write calls the inner service and then invalidates the scopes of the table in `contracts/cache-port.md`, inside a `finally`; a refused write (validation, conflict) and an inner exception still invalidate and rethrow unchanged; a cancelled caller still invalidates; an invalidation failure never changes the write's result (research R99, FR-1106, FR-1109)
- [X] T033 [P] [US2] Write `CacheInvalidationTests` in `tests/Acme.Ticketing.IntegrationTests/Caching/CacheInvalidationTests.cs` (this is `INT-04`'s verify step): for each kind, create appears in the lists and totals, update shows the new content and version on the same and on a second copy and an update with the old version is refused as before, delete disappears from lists and reads; venue rename shows in the event; venue delete is refused (409) while a current event uses it and both still read as before, and after that event is deleted the venue delete succeeds and the venue and venue list read as gone; event delete makes its ticket types and ticket type list 404; ticket type price change, create and delete show in the item, the list and `ticketsOffered`; a refused or failed write leaves the answer unchanged (SC-1102, spec US2 scenarios 1–7)
- [X] T034 [P] [US2] Write `CacheRaceTests` in `tests/Acme.Ticketing.IntegrationTests/Caching/CacheRaceTests.cs`: a read held between its database load and its store (a gate in a test-only repository decorator) while an update completes does not leave its old answer in the cache and the next read shows the new state (FR-1112, spec US2 scenario 8, research R99, R110)
- [X] T035 [P] [US2] Write `CacheSeederInvalidationTests` in `tests/Acme.Ticketing.IntegrationTests/Caching/CacheSeederInvalidationTests.cs`: after `DevDataSeeder` runs for a tenant whose answers were cached, the next reads return the seeded data, not the older answers (research R108)

### Implementation for User Story 2

- [X] T036 [US2] Add invalidation to the write methods of `src/Acme.Ticketing.Application/Caching/CachedVenueService.cs`, `CachedEventService.cs` and `CachedTicketTypeService.cs` (call the inner service, then `CacheInvalidator` in a `finally`, never with the caller's token, result and exceptions unchanged; the event id for ticket type scopes comes from the request or the inner result). Make T032, T033 and T034 pass
- [X] T037 [US2] Make `src/Acme.Ticketing.Infrastructure/Persistence/Seeding/DevDataSeeder.cs` call `CacheInvalidator` for the seeded tenant's `venues`, `events` and each seeded event's `ticket-types` scope after it saves (only when the cache is enabled; a failure is logged by the invalidator and never stops the seeder). Make T035 pass

**Checkpoint**: US1 and US2 together give a cache that is both fast and never older than an acknowledged write.

---

## Phase 5: User Story 3 - The service keeps working when the cache does not (Priority: P1)

**Goal**: A stopped, slow or failing cache never produces an error, a different status or a refused write; an outage costs the limit only a few times per period; after recovery no answer older than a write made during the outage is served, with no restart and no operator action.

**Independent Test**: Cut the cache link, call every read and write (normal answers, fallbacks counted and logged once per period), write during the outage, restore the link and read: the new content, never the old.

### Tests for User Story 3 ⚠️ write first, confirm they fail

- [X] T038 [P] [US3] Write `CircuitBreakerTests` and `CacheGuardTests` in `tests/Acme.Ticketing.IntegrationTests/Caching/` with `FakeTimeProvider`: the breaker opens after `Cache:Breaker:FailuresBeforeOpen` consecutive failures, a success resets the count, calls while open return `circuit-open` at once without calling the cache, after `Cache:Breaker:OpenSeconds` exactly one probe is let through and its success closes and its failure reopens; the guard returns `timeout` at the limit without an exception, converts Redis, socket and script errors into `Unavailable(error)`, rethrows the caller's own cancellation, and logs one warning per reason per 30 seconds with a suppressed count and no key, payload or connection string (research R103, FR-1109, FR-1110, FR-1117)
- [X] T039 [P] [US3] Write `CacheEpochTests` in `tests/Acme.Ticketing.IntegrationTests/Caching/CacheEpochTests.cs`: the epoch is read at most every `Cache:EpochCheckSeconds` and before the first cache use after a failure ("distrust"); raising it uses `UPDATE cache_epoch SET epoch = epoch + 1` and reads it back, adopted at once; a raise that fails sets `bumpPending` and every lookup and store returns `epoch-pending` until a retry (at most once a second) succeeds; a restarted copy reads the epoch on first use; concurrent raises are harmless because readers compare for inequality (research R101, `data-model.md` `cache_epoch.epoch`)
- [X] T040 [P] [US3] Write `CacheEpochMigrationTests` in `tests/Acme.Ticketing.IntegrationTests/Persistence/CacheEpochMigrationTests.cs`: migrate to the latest 006 migration, apply `AddCacheEpoch`, assert no existing table or column changed, the table `cache_epoch` has `pk_cache_epoch`, `CHECK (id = 1)` (`data-model.md` `cache_epoch.id`), `epoch` bigint NOT NULL (`data-model.md` `cache_epoch.epoch`), exactly one row `(1, 0)`, and no tenant, stamp, version or soft-delete column (`DAT-03`, `DAT-05`)
- [X] T041 [P] [US3] Write `CacheOutageTests` in `tests/Acme.Ticketing.IntegrationTests/Caching/CacheOutageTests.cs` with the fault proxy: with the link cut, `BlackHole`d or delayed beyond the limit, every read and every write of all three kinds returns its usual status and body, no request exceeds the limit plus database time apart from the requests before the breaker opens (SC-1104), fallbacks are counted with their reason, the writes succeed; after `Restore()`, an item written during the outage reads as its new content on the same copy and on a second copy that never saw the failure within `Cache:EpochCheckSeconds` plus one second (SC-1105, spec US3 scenarios 1–5); a damaged value written directly to Redis is ignored, replaced and counted as `unreadable`; a partial partition test (copy A cut, copy B connected) documents the up-to-`EpochCheckSeconds` lag of R101 as an asserted bound, not as a guarantee
- [X] T042 [P] [US3] Write `CacheSettingsStartTests` in `tests/Acme.Ticketing.IntegrationTests/Caching/CacheSettingsStartTests.cs`: off (the default, no `Cache__*` keys) starts with no Redis client created and no `cache.*` counters; on and unreachable starts and falls back (`AbortOnConnectFail=false`); on with `Cache:TtlSeconds=0`, `Cache:OperationTimeoutMilliseconds=0` or an unknown provider stops at start naming that key; provider `Redis` without or with an unparseable connection string stops naming `Cache:Redis:ConnectionString` and the failure text never contains the value; provider `Memory` outside Development logs one warning at start (`contracts/settings.md`, FR-1114, FR-1118)

### Implementation for User Story 3

- [X] T043 [P] [US3] Add `src/Acme.Ticketing.Infrastructure/Caching/CircuitBreaker.cs` (about 60 lines: consecutive failures, open period, one probe, state readable by the health check, `TimeProvider`) and `src/Acme.Ticketing.Infrastructure/Caching/CacheLog.cs` (source-generated `ILogger` messages for the events of `contracts/telemetry.md`; none takes a key, a payload, a shape version or the connection string as a parameter). Make the breaker cases of T038 pass
- [X] T044 [US3] Add `src/Acme.Ticketing.Infrastructure/Caching/CacheGuard.cs`: per-call linked cancellation with `Cache:OperationTimeoutMilliseconds`, breaker use, conversion of every provider failure into `Unavailable(reason)`, `false` or `Failed`, rate-limited warnings with the `ICorrelationContext` id. Make the guard cases of T038 pass
- [X] T045 [US3] Add the epoch: `src/Acme.Ticketing.Infrastructure/Persistence/Configurations/CacheEpochConfiguration.cs` with the plain class `CacheEpochRow` (table `cache_epoch`, key and `CHECK (id = 1)` of `data-model.md` `cache_epoch.id`, `epoch` as `data-model.md` `cache_epoch.epoch`, no tenant filter, no stamps, no interceptor involvement) and its `DbSet` in `src/Acme.Ticketing.Infrastructure/Persistence/TicketingDbContext.cs`; create the migration `dotnet ef migrations add AddCacheEpoch --project src/Acme.Ticketing.Infrastructure --startup-project src/Acme.Ticketing.Api --output-dir Persistence/Migrations`, edit it to insert the row `(1, 0)` and write its `Down`; run `dotnet ef migrations has-pending-model-changes` (none) and discard any lock file change. Make T040 pass
- [X] T046 [US3] Add `src/Acme.Ticketing.Infrastructure/Caching/EfCacheEpochStore.cs` (reads and raises the row through a service scope with `ExecuteUpdateAsync`) and `src/Acme.Ticketing.Infrastructure/Caching/CacheEpoch.cs` (`ICacheEpoch`: cached value, refresh on distrust and every `Cache:EpochCheckSeconds`, raise, `bumpPending` with a one-second retry). Make T039 pass
- [X] T047 [US3] Put guard and epoch into `src/Acme.Ticketing.Infrastructure/Caching/RedisReadCache.cs`: every call goes through `CacheGuard`; scope keys use the real epoch; a lookup or store under a pending bump returns `Unavailable(epoch-pending)`; a failed invalidation raises the epoch and returns `EpochRaised`, and `Failed` only when that fails too; any breaker transition or failed call sets distrust. Register the breaker, guard, epoch and store in `CachingServiceCollectionExtensions`. Make T041 and T042 pass (the start-failure cases of T042 that need the connection-string rule wait for T052)

**Checkpoint**: the cache is safe to lose and to bring back.

---

## Phase 6: User Story 4 - Operators can see and tune the cache (Priority: P2)

**Goal**: Operators see hits, misses, fallbacks and invalidations per kind, get a degraded (never failed) readiness while the breaker is open, set the cache through documented settings with the connection string handled as a secret, and start Redis next to PostgreSQL locally.

**Independent Test**: Make reads, a write and a forced failure and check the counters, the warning and `/health/ready`; set a bad TTL and check the start failure names the setting; follow the README to a hit in under 10 minutes.

### Tests for User Story 4 ⚠️ write first, confirm they fail

- [X] T048 [P] [US4] Write `CacheTelemetryTests` in `tests/Acme.Ticketing.IntegrationTests/Caching/CacheTelemetryTests.cs` with a `MeterListener`: reads and a write produce `cache.hits`, `cache.misses`, `cache.fallbacks{reason}` and `cache.invalidations{outcome}` per `kind`; a read is exactly one of hit, miss or fallback; across a run of two organizers with many IDs no tag value other than those of `contracts/telemetry.md` appears, and none holds a tenant, user, item ID, key or content (SC-1101 counts, FR-1116)
- [X] T049 [P] [US4] Write `CacheHealthAndLogTests` in `tests/Acme.Ticketing.IntegrationTests/Caching/CacheHealthAndLogTests.cs`: `/health/ready` includes a check named `cache` only when the cache is enabled; it is `Degraded` (HTTP 200, never `Unhealthy`) while the breaker is open and `Healthy` otherwise, and does not call Redis; during an outage the log has warnings with the reason and correlation id and, over the whole run, no cached content and no connection string (the `InMemoryLogSink` scan); a flood of failures logs one warning per reason per 30 seconds (`contracts/telemetry.md`, FR-1117)
- [X] T050 [P] [US4] Extend the secret-settings tests in `tests/Acme.Ticketing.IntegrationTests/Configuration/` (find the existing test of `docs/operations/secrets.md`) so `Cache:Redis:ConnectionString` is the fourth secret setting: required when the cache is on with provider `Redis`, absent from `appsettings*.json`, never printed in a startup message, a log line or an exception text (`SEC-04`, FR-1118)

### Implementation for User Story 4

- [X] T051 [US4] Register `CacheTelemetry.MeterName` with `.AddMeter(...)` in `src/Acme.Ticketing.Api/Observability/OpenTelemetrySetup.cs` next to the existing meters. Make T048 pass
- [X] T052 [P] [US4] Add `src/Acme.Ticketing.Infrastructure/Caching/RedisOptions.cs` (`Cache:Redis:ConnectionString`, secret, required and parseable when enabled with provider `Redis`, message names the key and never repeats the value) and `src/Acme.Ticketing.Infrastructure/Caching/CacheHealthCheck.cs` (name `cache`, tag `ready`, registered only when enabled, `Degraded` while the breaker is open, never `Unhealthy`, no Redis call); register both in `CachingServiceCollectionExtensions`. Make T049 and T050 pass
- [X] T053 [P] [US4] Update the settings files: `src/Acme.Ticketing.Api/appsettings.json` gets `"Cache": { "Enabled": false, … }` with the non-secret defaults of `contracts/settings.md` and no connection string; `docker-compose.yml` gets the `redis` service (image pinned by digest like PostgreSQL, `--requirepass ${REDIS_PASSWORD:?…}`, `--maxmemory 256mb --maxmemory-policy allkeys-lru`, `--save "" --appendonly no`, port bound to `127.0.0.1:${REDIS_PORT:-6379}`, `redis-cli ping` health check); `.env.example` gets `REDIS_PASSWORD`, `REDIS_PORT=6379`, `Cache__Enabled=true`, `Cache__Provider=Redis` and `Cache__Redis__ConnectionString=` with a placeholder (research R109, FR-1119, `DEL-01`)
- [X] T054 [US4] Run the settings tests again (`CacheSettingsStartTests` of T042 must now pass in full, including the start failures naming `Cache:Redis:ConnectionString`) and walk through [quickstart.md](quickstart.md) steps 1 and 7 against `docker compose up -d`; note the result for the compliance report

**Checkpoint**: all four stories work and are observable.

---

## Phase 7: Polish & Cross-Cutting Concerns

**Purpose**: Architecture rule, documentation as built, CI legs, the three suite modes, coverage, the compliance report.

- [X] T055 [P] Add the architecture test `StackExchange_Redis_is_referenced_only_from_infrastructure` to `tests/Acme.Ticketing.ArchitectureTests/LayerDependencyTests.cs` (the follow-up that `docs/integrations.md` named for this package) and check that `CompositionRootTests.cs` still passes with `AddReadCache` called from `AddInfrastructure` only (`TST-05`, `CB-03`)
- [X] T056 [P] Write `docs/adr/0024-read-cache-as-service-decorators-with-scope-tokens.md` (what is cached and why decorators rather than repositories, key grammar, invalidation table, compare-and-store, live figures, providers, no first-level cache, why not `IDistributedCache` or `HybridCache`) and `docs/adr/0025-failure-and-recovery-of-the-read-cache.md` (timeout and breaker, database epoch and its precedent `JobLease`, the two stated bounds of research R101, alternatives); add both to `docs/adr/README.md` (research R112, FR-1121)
- [X] T057 [P] Update the documents: `docs/integrations.md` (the cache as built, the table row no longer "proposal", the correction that the decorators sit over services, not repositories, and the closed package-confinement follow-up), `docs/architecture.md` (diagram, decisions table with ADR 0024 and 0025), `docs/operations/secrets.md` (fourth secret setting with supply route, rotation by restart, startup check and its test), `README.md` (structure, configuration table with every key of `contracts/settings.md`, getting started with the user-secret command, how to switch the cache off, how to see a hit by metrics or `redis-cli`), and the one line in `CLAUDE.md` that says Compose starts PostgreSQL only
- [X] T058 [P] Add the two extra CI legs to `.github/workflows/ci.yml`: `ACME_TEST_CACHE=redis` and `ACME_TEST_CACHE=unreachable` running the integration tests in parallel with the default job, so wall time does not triple; the existing `Category!=Performance` filter stays (research R110)
- [X] T059 Run the full suite in all three modes from `backend/`: default, `ACME_TEST_CACHE=redis` and `ACME_TEST_CACHE=unreachable`, each with `--filter "Category!=Performance"`; all must pass with the same results (SC-1104, FR-1120). Fix any failure at its cause (a test that depends on cache timing is a test bug; a real difference in status or body is a product bug)
- [X] T060 Run the checks that gate CI: `dotnet format --verify-no-changes`, `dotnet build -c Release` (0 warnings), `dotnet ef migrations has-pending-model-changes`, the coverage run and `reportgenerator` for `Acme.Ticketing.Domain` and `Acme.Ticketing.Application` (≥ 80 % lines, SC-1109), and `CachePerformanceTests` locally; record the p95 figures, including the ticket type finding of T031
- [X] T061 Update `docs/compliance-report.md`: `INT-04` from Deferred to Pass with result, implementing files and covering tests (verify step: `CacheInvalidationTests`); evidence added for `SEC-06`, `SEC-04`, `OBS-02`, `OBS-04`, `OBS-05`, `CB-02`, `CB-03`, `TST-02`, `TST-04`, `TST-05`, `CB-04`, `DEL-01`, `DEL-05`; update the summary counts, the not-counted table, the evidence run (test counts, coverage, p95 figures), the known gaps (the partial-partition lag and the crash-before-invalidation window of research R101), and tick every task in this file (`OPS-04`)
- [X] T062 Run the remaining steps of [quickstart.md](quickstart.md) (2–6) against the local Compose setup and record any difference from the document; fix the document or the code as the difference requires

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: no dependencies. T002 needs T001.
- **Foundational (Phase 2)**: needs Phase 1. Blocks every story.
- **US1 (Phase 3)**: needs Phase 2. The MVP.
- **US2 (Phase 4)**: needs US1 (it edits the same three decorators and relies on the Redis adapter and the wiring).
- **US3 (Phase 5)**: needs US1 (it extends `RedisReadCache`). It does not need US2 for its code, but `CacheOutageTests` (T041) needs writes to invalidate, so run T041 after US2.
- **US4 (Phase 6)**: needs US3 for the breaker state (T052) and US1 for the meter use. The telemetry test T048 also needs US2 for invalidation counts.
- **Polish (Phase 7)**: needs all stories. T055–T058 can start once their subjects exist.

### Within Each Phase

- Tests first and failing, then implementation (T003–T009 before T010–T016; T019–T025 before T026–T030; and so on).
- T014 needs T010–T013. T015 needs T010, T012 and T014's counters. T016 needs T010.
- T028 and T029 need T014 and T027. T030 needs T026, T028 and T029.
- T036 needs T015 and T028–T029. T037 needs T015.
- T044 needs T043. T046 needs T045. T047 needs T044 and T046.

### Parallel Opportunities

- Phase 2 tests T003–T009 are different files and can be written together; so can T010, T011, T012, T013 and T016 once the tests exist.
- Phase 3 tests T019–T025 and T031 are all separate files.
- Phase 5 tests T038–T042 are separate files; T043 and T045 can proceed in parallel (different files).
- Phase 7 T055–T058 are independent files.

## Parallel Example: User Story 1

```text
# Write the failing tests together:
T019 CachedVenueServiceTests + CachedEventServiceTests
T020 CachedTicketTypeServiceTests + CachedTicketTypeMapperTests
T021 RedisReadCacheTests
T022 CacheHitMissTests
T023 CacheTenantIsolationTests
T024 CacheLiveFiguresTests
T025 CacheBurstTests

# Then implement: T026 (Redis adapter) and T027 (cached shapes) in parallel, then T028, T029, T030
```

## Implementation Strategy

### MVP first

1. Phase 1 and Phase 2.
2. Phase 3 (US1). **Stop and validate**: with `Cache__Enabled=true` and the Memory or Redis provider, the six reads hit after one miss, per organizer. Do not switch the cache on anywhere shared yet: without US2 a write is not invalidated.
3. Phase 4 (US2) makes it correct. US1 and US2 together are the smallest thing that is safe to switch on in a single-copy local run.
4. Phase 5 (US3) makes it safe to run against a real, failing Redis and with many copies.

### Incremental delivery

1. Foundation, then US1 → US2 → US3 → US4, each ending at its checkpoint with its tests green in all three suite modes once T017 exists.
2. Commit by size: the foundation with US1 is one meaningful commit, US2 and US3 are one each, US4 with the polish tasks is the last (CLAUDE.md "Commit messages").

## Notes

- The cache stays **off by default** all the way through, and the existing suites must be unchanged with it off (FR-1114).
- No write path may read through a decorator: `GetAsync` is never called by `UpdateAsync`, `DeleteAsync` or order placing (FR-1108); T008 guards the next writer.
- Two guarantees are weaker than the spec's wording in narrow cases (research R101): a copy that never saw a failure can lag a failed invalidation by up to `Cache:EpochCheckSeconds`, and a process that dies between commit and invalidation leaves answers that live until their TTL. T041 asserts the first as a bound and T061 and ADR 0025 record both.
- `CachePerformanceTests` can fail the 40 % goal for ticket types because the counts query stays (research R102). That result goes back to the spec, not into a quieter threshold.

## Phase 8: Convergence

- [X] T063 Resolve the unmet SC-1101 40 % p95 target: measure CachePerformanceTests against a database with network latency or a larger data set, and record the result in docs/compliance-report.md known gaps; if the target still fails, ask the owner to amend SC-1101 via /speckit-specify (spec.md is not edited here) per SC-1101 (partial)
