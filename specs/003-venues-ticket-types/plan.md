# Implementation Plan: Venues and Ticket Types

**Branch**: `003-venues-ticket-types` | **Date**: 2026-12-02 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `specs/003-venues-ticket-types/spec.md`

## Summary

Add two organizer-owned resources that follow the events reference pattern (`API-01`). Venues live
at `/api/v1/venues`, and ticket types are nested at `/api/v1/events/{eventId}/ticket-types`. Events
get an optional venue. `Venue` and `TicketType` are `Entity` + `ITenantOwned` + `IAuditable`, so
the 001/002 tenant filter, stamping, versioning and audit interceptor cover them with no new
mechanism. `Event` becomes the aggregate root of its ticket types (research R39). Its methods
enforce every rule that spans ticket types: the limit of 50, one currency, unique names, sales end
≤ event end, the ended-event lock, and tickets offered ≤ venue capacity. Ticket type changes leave
the event entry unchanged, so the event's version never moves (clarification Q2).

The capacity rule must hold under concurrent writers, and the loser must get the capacity
validation error, never 409 (clarification Q3). Each capacity-relevant change therefore runs in one
transaction that takes row locks in a fixed order: event `FOR UPDATE`, then venue `FOR SHARE`, and
venue `FOR UPDATE` for capacity changes and deletes. It then loads, checks and saves (R40). Names
are unique ignoring case through a generated `lower(name)` column with a unique index (R41).
Countries and currencies are ISO tables in Domain. Time zones come from NodaTime's embedded IANA
database behind `ITimeZoneCatalog`, because the chiseled image has no `tzdata` (R42). Prices are
exact decimals with the currency's scale (R43). One additive migration keeps every existing event
with no venue. Decisions and alternatives: [research.md](research.md) (R38–R51).

## Technical Context

**Language/Version**: C# 14 / .NET 10 (LTS), SDK pinned in `global.json` (unchanged)

**Primary Dependencies**: as in 002, plus **NodaTime** 3.x (Infrastructure only, for its embedded
IANA time zone database; research R42). Lock files are updated on purpose for it. No other new
packages.

**Storage**: PostgreSQL 18 via EF Core 10. New tables `venues` and `ticket_types` (stored generated
`normalized_name` columns, check constraints, unique indexes), and a new nullable `events.venue_id`
with FK `ON DELETE SET NULL`, all in one additive migration `AddVenuesAndTicketTypes`. Row locks
(`FOR UPDATE` / `FOR SHARE`) are raw SQL in Infrastructure repositories.

**Testing**: xUnit v3, NSubstitute, Shouldly, Testcontainers.PostgreSql, Respawn, ArchUnitNET
(unchanged). New unit tests for the `Venue`/`TicketType`/`Event` aggregate rules and the reference
tables, and integration tests for both resources. The existing authorization matrix, isolation,
role, audit, migration, seeder and OpenAPI tests are extended. New concurrency
(`CapacityConcurrencyTests`, 50 repetitions) and performance (SC-206) tests (research R50).

**Target Platform**: Linux container (chiseled, non-root), unchanged. Time zone validation must
work without OS `tzdata`.

**Project Type**: Web service (REST API), single backend solution

**Performance Goals**: SC-206: p95 < 1 s for venue list and get and ticket type list and get, with
1 000 venues and 10 000 ticket types for one organizer, on a developer machine
(`Category=Performance`). Capacity-relevant writes hold row locks for one short transaction.

**Constraints**: 0 build warnings. Tenant only from the token. Ticket type changes never change the
event's version. Capacity is never exceeded, and a lost race returns 400, not 409. Every constraint
violation returns 409, never 500. The event response shape is unchanged apart from `venue`. The
migration is additive and backward compatible.

**Scale/Scope**: 10 new endpoints (5 venues + 5 ticket types). Events get the `venueId`
input/filter and the `venue` output. 2 new entities, 4 new permissions, 1 migration, 2 ADRs. No new
checklist item is completed (spec Assumptions). The items exercised are in the table below.

No `NEEDS CLARIFICATION` remains. All open choices are resolved in [research.md](research.md).

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Principle | How this plan complies | Status |
|---|---|---|
| **I. Clean Architecture & One Composition Root** | `Venue`, `TicketType`, the `Event` aggregate methods, `CountryCodes`, `CurrencyCodes` and `DomainConflictException` are plain C# in Domain, with no packages. Services, commands and responses, Mapperly mappers, repository interfaces and `ITimeZoneCatalog` are in Application. EF configurations, repositories with lock SQL, the NodaTime catalog, the migration and seed data are in Infrastructure. Controllers, request DTOs and validators are in Api. Registrations go only through `AddApplication()` / `AddInfrastructure()` / `AddApi()`, and `Program.cs` is unchanged (`CB-03`). Commands become entities only through `Venue.Create`/`Update` and `Event.AddTicketType`/`UpdateTicketType`/`RemoveTicketType` (`A03`). Responses are dedicated records with no `TenantId` and no entity (`API-08`). Provider-specific SQL (locks, generated columns, `scale()`/regex checks, unconstrained `numeric`) is only in Infrastructure (`DAT-02`). The existing ArchUnitNET rules cover the new types and keep NodaTime out of Domain and Application (`TST-05`). | ✅ |
| **II. Tenant Isolation (NON-NEGOTIABLE)** | `Venue` and `TicketType` are `ITenantOwned`, so the named `Tenant` filter and tenant stamping apply automatically. Ticket types are reached only through an event loaded under the tenant and soft-delete filters (R38). The raw lock SQL is not run through EF's filters, so it names `tenant_id` (and `is_deleted = false`) explicitly. Integration tests cover it, and it is recorded in Complexity Tracking. A foreign venue ID on an event gives the same 400 as an unknown one (US2-3). Foreign venues, events and ticket types → 404. `TST-04`: the endpoint-enumerating matrix covers the 10 new operations (401/403/404), and `TenantIsolationTests` covers SC-201. No cache, file or job is added. | ✅ |
| **III. Secure by Default** | Every new action has `[Authorize(Policy = …)]` with one of the 4 new permission constants. The policies are generated from `Permissions.All` with the active-organizer requirement (`SEC-01`, `SEC-02`). The role table is extended in its one place (`RolePermissions`). No secrets or settings are added. Venue addresses are organizer business data, not personal data, and request bodies are still not logged (`SEC-05`). The NodaTime package goes through the `SEC-08` scan. Rate limiting, CORS and `no-store` apply unchanged (`API-11`–`API-13`). | ✅ |
| **IV. Audit Trail & Data Integrity** | `IAuditable` on both entities → `venue.*` and `ticket-type.*` records from the 002 interceptor, in the same transaction, append-only. Price changes, a constitution-required audited action, show the old and new price (`SEC-07`, R48). New entities derive from `Entity`: UUID v7, stamps, version token (`D04`, `D06`, `D07`). A stale version → 409 (`DAT-04`). Hard delete for venues and ticket types, and events stay soft-deleted (`D05`). PKs, FKs, unique indexes, NOT NULL, max lengths and check constraints are in mappings and the migration, and violations (unique with a specific detail, check, FK) → 409 (`DAT-05`, FR-225, R41). `IVenueRepository` extends the shared `IRepository<T>`. `ITicketTypeRepository` has only reads and `MarkUpdated`, because ticket types are written through the `Event` aggregate (R39). The unit of work gains a transaction wrapper (`DAT-01`). The migration is additive and not auto-applied in Production (`DAT-03`). Seed data is idempotent, for Development and Testing only (`DAT-06`). | ✅ |
| **V. Uniform API Contract** | Kebab-case plural resources, nested two levels for real ownership (`API-02`, `API-14`). 201 + `Location`, 204 delete, 405 + `Allow` (`API-15`). Envelope from the existing filter. The ticket type list adds `meta.ticketsOffered` through a generic extension on `PagedResult`/`EnvelopeMeta`, not by hand (`API-05`, R47). Errors are ProblemDetails from the central handler, which now also maps `DomainConflictException` → 409 (`API-06`, `API-07`). FluentValidation for every request, with the rules repeated in Domain (`API-04`). Offset paging 20/100, allow-listed filters and sorts, ID tie-break, unknown → 400 (`API-09`). OpenAPI gets the new operations, their permission text and their error responses (`API-03`). Idempotency keys are not needed: these are admin CRUD operations, not orders or payments (`API-10` arrives in 004). | ✅ |
| **VI. Observable & Resilient Operations** | No new logging paths. Failures are logged once by the existing handler with the correlation ID (`OBS-01`, `OBS-02`). Every new async method forwards `CancellationToken`, including into the transaction delegate, and CA2016 stays an error (`OBS-06`). Lock SQL and queries go through Npgsql, so they get database spans (`OBS-05`). Readiness is unchanged. | ✅ |
| **VII. Verified Quality & Delivery** | No new settings (`CB-04` unchanged). NodaTime is added in `Directory.Packages.props`, and the lock files are regenerated on purpose (`CB-08`). Format and 0 warnings (`CB-06`, `CB-07`). Domain and Application unit tests keep coverage ≥ 80 % (`TST-01`, `TST-02`). Integration tests cover CRUD, validation, isolation, audit, concurrency and the migration on Testcontainers (`TST-03`). README, `docs/architecture.md` and ADRs 0015–0016 are updated (`DEL-05`), and so is the compliance report (`OPS-04`). | ✅ |
| **VIII. Frontend Apps** | N/A: backend-only feature. The venue, ticket type and `venue`-on-event shapes are what the 008 organizer portal and the 009 storefront will consume through the generated client. | N/A |
| **Stack table** | Every choice comes from the Effective Answers: modules Venues and TicketTypes (`A02`), EF Core + PostgreSQL + migrations (`D01`–`D03`), UUID v7, per-entity delete, stamps, concurrency (`D04`–`D07`), permission policies (`I02`), shared DB + `TenantId` (`I04`), audit (`SEC04`). NodaTime is a data library that replaces no Effective Answer (research R42). | ✅ |
| **Phase 2 / 3 deferrals** | No cache (`INT-04`): venue and ticket type reads go through repositories, which are the seam for a cached decorator. The tenant-scoped key rule then applies. No object storage for venue images (`INT-05`): `Venue` can gain an image reference later without changing existing fields. No real-time push of ticket availability (`INT-07`, 004+). | ✅ |

**Gate result (pre-research)**: PASS against constitution v1.1.1. There are no 002 Complexity
Tracking entries to carry forward except the externally assigned `Organizer.Id`, which is
unchanged.

**Gate result (post-design re-check)**: PASS with one justified deviation.
[data-model.md](data-model.md) keeps `TenantId` out of every request and response.
[contracts/](contracts/) document every new operation with its permission and its 400/404/409
outcomes, and the events delta is additive except that a full-replace `PUT` without `venueId`
removes the venue, which follows 001's full-replace rule. The raw lock SQL that does not use the
EF tenant filter is recorded in Complexity Tracking.

## Checklist items exercised by this feature

No checklist item is newly completed (spec Assumptions). `docs/compliance-report.md` adds the new
evidence to these rows:

| Area | Items | Evidence added |
|---|---|---|
| API | API-01, API-04, API-05, API-09, API-14, API-15 | Venues and ticket types follow the events pattern; validators; envelope with `ticketsOffered`; paging, filters and sorts; nested route; 201/204/405 |
| Data | DAT-01, DAT-04, DAT-05 | Repositories and transaction wrapper; stale versions → 409; constraints, unique indexes and FK/check → 409 |
| Security | SEC-02, SEC-06, SEC-07 | 4 new permissions and the role table; tenant-owned entities and lock SQL scoped to the tenant; price-change audit |
| Testing | TST-03, TST-04 | New integration tests; matrix covers 10 new operations |
| Delivery / Ops | DEL-05, OPS-04 | ADRs 0015–0016, README, architecture doc, report |

## Project Structure

### Documentation (this feature)

```text
specs/003-venues-ticket-types/
├── spec.md
├── plan.md                        # This file
├── research.md                    # Phase 0 decisions (R38–R51)
├── data-model.md                  # Venue, TicketType, Event changes, abstractions, validation, seed data
├── quickstart.md                  # Validation guide
├── contracts/
│   ├── venues-api.md              # /api/v1/venues
│   ├── ticket-types-api.md        # /api/v1/events/{eventId}/ticket-types
│   ├── events-api-changes.md      # venueId input and filter, venue output
│   └── permissions-and-audit.md   # Role table for new operations, new audit item types
├── checklists/
│   └── requirements.md
└── tasks.md                       # Phase 2 (/speckit-tasks; not created here)
```

### Source Code (repository root)

> **Layout:** paths are relative to `backend/` unless they start with `docs/` or `specs/`.
> New files are marked `+` and changed files `~`.

```text
Directory.Packages.props                         ~ NodaTime
src/
├── Acme.Ticketing.Domain/
│   ├── Common/DomainConflictException.cs        + domain rule answered with 409 (duplicate ticket type name)
│   ├── Reference/CountryCodes.cs                + ISO 3166-1 alpha-2
│   ├── Reference/CurrencyCodes.cs               + ISO 4217 → minor units; price scale helpers
│   ├── Venues/Venue.cs                          + Create, Update(…, eventsOverNewCapacity)
│   ├── TicketTypes/TicketType.cs                + field rules; internal create/update used by Event
│   └── Events/Event.cs                          ~ VenueId, Venue, TicketTypes, TicketsOffered; Create/Update take venue; Add/Update/RemoveTicketType
├── Acme.Ticketing.Application/
│   ├── Abstractions/IUnitOfWork.cs              ~ ExecuteInTransactionAsync
│   ├── Abstractions/ITimeZoneCatalog.cs         +
│   ├── Common/PagedResult.cs                    ~ optional Extra meta
│   ├── Identity/Permissions.cs                  ~ venues:read/write, ticket-types:read/write
│   ├── Identity/RolePermissions.cs              ~ FR-220 columns
│   ├── Venues/                                  + IVenueRepository, VenueService, VenueModels, ListVenuesQuery, VenueMapper
│   ├── TicketTypes/                             + ITicketTypeRepository, TicketTypeService, TicketTypeModels, ListTicketTypesQuery, TicketTypeMapper
│   ├── Events/                                  ~ IEventRepository (lock, GetForChange, counts), + EventLock (locked row's venue ID), EventService (venue + transaction), EventModels (VenueId, EventVenueResponse), ListEventsQuery (VenueId), EventMapper
│   └── DependencyInjection.cs                   ~ new services
├── Acme.Ticketing.Infrastructure/
│   ├── Persistence/
│   │   ├── Configurations/VenueConfiguration.cs        +
│   │   ├── Configurations/TicketTypeConfiguration.cs   +
│   │   ├── Configurations/EventConfiguration.cs        ~ venue FK (SET NULL), index, ticket types navigation
│   │   ├── Repositories/VenueRepository.cs             + LockAsync, NameExistsAsync, SearchAsync
│   │   ├── Repositories/TicketTypeRepository.cs        + GetAsync, SearchAsync (+ ticketsOffered)
│   │   ├── Repositories/EventRepository.cs             ~ LockAsync, GetForChangeAsync, counts, venue filter, root-only Update, Include(Venue)
│   │   ├── Repositories/UnitOfWork.cs                  ~ transaction wrapper; unique-violation detail by constraint name; FK violation → 409
│   │   ├── Migrations/<ts>_AddVenuesAndTicketTypes.cs  +
│   │   └── Seeding/DevDataSeeder.cs                    ~ venues, event venues, ticket types
│   ├── TimeZones/NodaTimeZoneCatalog.cs         + ITimeZoneCatalog over DateTimeZoneProviders.Tzdb
│   └── DependencyInjection.cs                   ~ repositories, catalog
└── Acme.Ticketing.Api/
    ├── Controllers/V1/VenuesController.cs       +
    ├── Controllers/V1/TicketTypesController.cs  + route events/{eventId:guid}/ticket-types
    ├── Controllers/V1/EventsController.cs       ~ venueId in list allow-list
    ├── Contracts/Venues/*.cs                    + Create/Update/List requests + validators
    ├── Contracts/TicketTypes/*.cs               + Create/Update/List requests + validators
    ├── Contracts/Events/*.cs                    ~ venueId
    ├── Mapping/VenuesApiMapper.cs               +
    ├── Mapping/TicketTypesApiMapper.cs          +
    ├── Mapping/EventsApiMapper.cs               ~ venueId
    ├── Infrastructure/Envelope.cs               ~ EnvelopeMeta extension data
    ├── Infrastructure/EnvelopeResultFilter.cs   ~ copies PagedResult.Extra
    ├── Infrastructure/GlobalExceptionHandler.cs ~ DomainConflictException → 409
    └── Acme.Ticketing.Api.http                  ~ venue and ticket type requests

tests/
├── Acme.Ticketing.UnitTests/
│   ├── Domain/Venues/VenueTests.cs                         +
│   ├── Domain/TicketTypes/TicketTypeTests.cs               +
│   ├── Domain/Events/EventTicketTypeTests.cs               + aggregate rules
│   ├── Domain/Events/EventVenueTests.cs                    + FR-210, FR-217 on Update
│   ├── Domain/Reference/CountryCodesTests.cs, CurrencyCodesTests.cs  +
│   ├── Application/Venues/VenueService*Tests.cs            +
│   ├── Application/TicketTypes/TicketTypeService*Tests.cs  +
│   ├── Application/Events/EventService*Tests.cs            ~ venue resolution, transaction
│   └── Application/Identity/RolePermissionsTests.cs        ~ new columns
├── Acme.Ticketing.IntegrationTests/
│   ├── Venues/{Create,Get,List,Update,Delete}VenueTests.cs + US1
│   ├── TicketTypes/{Create,Get,List,Update,Delete}TicketTypeTests.cs  + US3
│   ├── TicketTypes/CapacityConcurrencyTests.cs             + SC-203, 50 repetitions per scenario
│   ├── Events/EventVenueTests.cs                           + US2
│   ├── Security/AuthorizationMatrixTests.cs                ~ (auto-enumerated) + expected permission per new route
│   ├── Security/RolePermissionTests.cs, TenantIsolationTests.cs  ~ new operations
│   ├── Audit/AuditTrailTests.cs                            ~ venue/ticket-type records, price change, venueId change
│   ├── Persistence/MigrationTests.cs, DevDataSeederTests.cs  ~ SC-205, seed idempotency
│   ├── OpenApi/VenuesOpenApiTests.cs, TicketTypesOpenApiTests.cs  +; EventsOpenApiTests.cs ~
│   ├── Performance/VenuesAndTicketTypesPerformanceTests.cs  + SC-206
│   └── Infrastructure/TestData.cs                          ~ venue / ticket type helpers
└── Acme.Ticketing.ArchitectureTests/LayerDependencyTests.cs  ~ NodaTime only in Infrastructure

docs/
├── architecture.md                          ~ modules, aggregate, lock order in the write path
├── adr/0015-capacity-row-locks.md           +
├── adr/0016-reference-data-and-money.md     +
└── compliance-report.md                     ~
README.md                                    ~ permissions, routes, NodaTime
```

**Structure Decision**: Keep the four Clean Architecture projects and three test projects. Each new
module gets the same folders the Events module has in every layer (`Venues/`, `TicketTypes/`).
ISO reference tables go in a Domain `Reference/` folder because Domain rules need them. The
time zone catalog is in Infrastructure because it wraps a package.

## Key design notes

- **Write paths with locks** (research R40), all inside `IUnitOfWork.ExecuteInTransactionAsync`:
  - *Ticket type create/update/delete*: `events.LockAsync(eventId)` (missing → 404; returns the
    event's `venueId`) → if a venue is set, `venues.LockAsync(venueId, exclusive: false)` →
    `events.GetForChangeAsync` (with `Venue` and `TicketTypes`) → for update and delete, the
    ticket type is not in `TicketTypes` → 404 → for update, `version` ≠ stored version → 409 →
    aggregate method (rules #1–#7, so an ended event → 400 comes after a stale version) →
    `SaveChanges` → commit. Nothing is loaded before every lock is held, because a change tracker
    doesn't refresh a tracked entity and would keep a capacity read before the lock.
  - *Event update*: `events.LockAsync` → if `venueId` is set, `venues.LockAsync(shared)` (keep the
    result) → `GetForChangeAsync` → version check (409) → venue missing → 400 `venueId` → load the
    venue → `event.Update(…, venue, now)` → save.
  - *Event create with a venue*: `venues.LockAsync(shared)` (missing → 400 `venueId`) → load the
    venue → `Event.Create(…, venue, now)` → save.
  - *Venue update*: `venues.LockAsync(exclusive)` → load → version check → name check → if the
    capacity decreases, `events.CountOverCapacityAsync` → `venue.Update(…)` → save.
  - *Venue delete*: `venues.LockAsync(exclusive)` → `events.CountAtVenueAsync` → 409 or remove → save.
- **Why the event version stays put**: the aggregate adds or removes child entries and leaves the
  root `Unchanged`. `EventRepository.Update` sets only the root entry's state, because
  `DbSet.Update` would mark the loaded ticket types `Modified` and audit them falsely (R39).
  For a ticket type update, the service calls `ITicketTypeRepository.MarkUpdated` on that one
  ticket type, so an update that changes nothing still gets a new version and an audit record
  (spec edge case "An update that changes nothing").
- **Optimistic and pessimistic together**: locks serialize capacity-relevant writers. The `version`
  in the body still decides 409 for stale edits (`DAT-04`). The 001 event delete path (versioned
  soft-delete `UPDATE` with retry) is unchanged. It waits on an event lock if one is held.
- **Duplicate names**: checked first for a clear 409. The unique index on the generated
  `normalized_name` catches races, and `UnitOfWork` maps the constraint name to the same detail
  (R41).
- **Venue deletion and soft-deleted events**: the in-use check ignores deleted events. The FK's
  `ON DELETE SET NULL` clears `venue_id` on deleted events only. That database action does not
  touch their version and writes no audit record, which is acceptable for rows that are no longer
  served.
- **Time**: "event has ended" and "start not in the past" use `TimeProvider`, so tests use
  `FakeTimeProvider` as in 001.

## Complexity Tracking

One justified deviation. The 002 entry (`Organizer.Id` not UUID v7) is unchanged and not repeated.

| Violation | Why Needed | Simpler Alternative Rejected Because |
|---|---|---|
| Row-lock queries do not go through the EF Core named `Tenant` query filter (constitution II: "bypassing the filter requires an explicit, reviewed and tested justification") | `SELECT … FOR UPDATE` / `FOR SHARE` cannot be expressed in LINQ. EF Core can compose `FromSql` with the filters, but putting a locking clause inside a composed subquery is fragile across EF versions. The lock SQL therefore names `tenant_id = @tenant` (from `ITenantContext`) and, for events, `is_deleted = false` explicitly. It returns only whether the row exists and, for events, the row's `venue_id` (needed to lock the venue before anything is loaded); it returns no other data. The tracked load that follows goes through the normal filters. `TenantIsolationTests` checks that a foreign or deleted ID gets 404 / "venue not found" and takes no lock (task T079), and `CapacityConcurrencyTests` checks that the locks serialize writers. | Without locks, the capacity rule cannot be kept under concurrency with the required error type (research R40). `SERIALIZABLE` plus retries would avoid raw SQL, but under the SC-203 load it can run out of retries, and the loser would need extra handling to get the capacity error instead of 409. |
