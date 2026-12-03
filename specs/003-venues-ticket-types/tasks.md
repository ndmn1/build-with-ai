---

description: "Task list for feature 003: Venues and Ticket Types"
---

# Tasks: Venues and Ticket Types

**Input**: Design documents from `specs/003-venues-ticket-types/`

**Prerequisites**: [plan.md](plan.md), [spec.md](spec.md), [research.md](research.md), [data-model.md](data-model.md), [contracts/](contracts/), [quickstart.md](quickstart.md)

**Tests**: Required. The spec (FR-221, SC-201–SC-206) and the constitution (principle VII: `TST-01`–`TST-05`) require unit, integration and architecture tests for every acceptance scenario, the endpoint authorization matrix for every new operation, a 50-repetition concurrency test and Domain + Application line coverage ≥ 80 %. Within each story, write the tests first and confirm they fail before implementing.

**Organization**: Tasks are grouped by user story so each story is its own verifiable increment. Story phases follow spec priority: US1, US2, US3 (P1); US4 (P2). The schema for both new tables is built once in Foundational, because the plan calls for a single additive migration (`AddVenuesAndTicketTypes`). US2 needs US1's venues, and US3 uses the event lock and venue lookup added in US1 and US2; see "Dependencies & Execution Order".

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependency on an incomplete task)
- **[Story]**: The user story the task belongs to (US1–US4 from spec.md)
- Field constraints are cited as `data-model.md` `Entity.Field`; aggregate rules as data-model.md "Aggregate rules" #n; HTTP rules as `contracts/venues-api.md`, `contracts/ticket-types-api.md`, `contracts/events-api-changes.md` and `contracts/permissions-and-audit.md`. The cited document is canonical; tasks state only what they add.

## Path Conventions

> **Layout:** paths such as `src/...`, `tests/...` and `Directory.Packages.props` are relative to `backend/`. Paths starting with `docs/`, `specs/` or `README.md` are relative to the repository root (constitution v1.1.1).

Four Clean Architecture projects `src/Acme.Ticketing.{Domain,Application,Infrastructure,Api}/` and three test projects `tests/Acme.Ticketing.{UnitTests,IntegrationTests,ArchitectureTests}/`, unchanged (plan.md "Project Structure").

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Add the one new package and refresh the lock files deliberately.

- [X] T001 Add `NodaTime` (3.x) to `Directory.Packages.props` and a version-less `PackageReference` to `src/Acme.Ticketing.Infrastructure/Acme.Ticketing.Infrastructure.csproj` only; run `dotnet restore` to regenerate the affected `packages.lock.json` files on purpose (plan.md "Technical Context", research R42, `CB-08`), then confirm `dotnet restore --locked-mode` and `dotnet build -c Release` pass with 0 warnings

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: Reference data, the two new entities, the `Event` shape changes, the single migration, the transaction wrapper, the new permissions and the test helpers that every story uses.

**⚠️ CRITICAL**: No user story work can begin until this phase is complete.

### Tests for the foundation ⚠️ write first, confirm they fail

- [X] T002 [P] Create `CountryCodesTests` in `tests/Acme.Ticketing.UnitTests/Domain/Reference/CountryCodesTests.cs`: 249 codes; `de` / ` DE ` normalize to `DE`; `XX`, `D`, `DEU`, blank are unknown (research R42)
- [X] T003 [P] Create `CurrencyCodesTests` in `tests/Acme.Ticketing.UnitTests/Domain/Reference/CurrencyCodesTests.cs`: `EUR` 2, `JPY` 0, `KWD` 3 minor units; `eur` normalizes to `EUR`; `XTS`, `XXX`, `XDR`, `XAU` and unknown codes are refused; the scale helper accepts `10.500` EUR, refuses `10.005` EUR and `10.5` JPY, and normalizes `25` → `25.00` EUR and `1500` → `1500` JPY (research R42, R43)
- [X] T004 [P] Create `VenueTests` in `tests/Acme.Ticketing.UnitTests/Domain/Venues/VenueTests.cs`: one case per bound and per rule of `Venue.Create` / `venue.Update` in data-model.md "Venue" domain behaviour, including trimming, blank optional fields → `null`, country upper-casing, and a capacity decrease with `eventsOverNewCapacity > 0` throwing on `capacity` while an increase or `0` affected events passes (data-model.md `Venue.Name`, `Venue.AddressLine1`, `Venue.AddressLine2`, `Venue.City`, `Venue.Region`, `Venue.PostalCode`, `Venue.Country`, `Venue.TimeZone`, `Venue.Capacity`)
- [X] T005 [P] Create `TicketTypeTests` in `tests/Acme.Ticketing.UnitTests/Domain/TicketTypes/TicketTypeTests.cs`: every row of data-model.md "`TicketType` field rules", one case per bound, price scale normalization per currency, blank description → `null` (data-model.md `TicketType.Name`, `TicketType.Description`, `TicketType.Price`, `TicketType.Currency`, `TicketType.Quantity`, `TicketType.SalesStartsAt`, `TicketType.SalesEndsAt`); reach the internal factory through `InternalsVisibleTo("Acme.Ticketing.UnitTests")` on the Domain project if not already present
- [X] T006 [P] Extend `RolePermissionsTests` in `tests/Acme.Ticketing.UnitTests/Application/Identity/RolePermissionsTests.cs` with the FR-220 columns from data-model.md "Identity model (changes)": `venues:read`, `venues:write`, `ticket-types:read`, `ticket-types:write` per role, and the 002 columns unchanged
- [X] T007 [P] Create `TimeZoneCatalogTests` in `tests/Acme.Ticketing.IntegrationTests/Reference/TimeZoneCatalogTests.cs`: resolve `ITimeZoneCatalog` from the `ApiFactory` services; `europe/berlin` → `Europe/Berlin`, `UTC` known, `Mars/Base`, blank and `null` unknown (research R42)
- [X] T008 [P] Create `UnitOfWorkTests` in `tests/Acme.Ticketing.IntegrationTests/Persistence/UnitOfWorkTests.cs`: `ExecuteInTransactionAsync` commits on success and rolls back (no row, no audit record) when the delegate throws; a duplicate venue name inserted directly through the context gives `ConflictException` with "A venue with this name already exists." and a duplicate ticket type name "This event already has a ticket type with this name."; a foreign key violation gives `ConflictException`, not a 500 (research R40, R41, FR-225)
- [X] T009 [P] Extend `MigrationTests` in `tests/Acme.Ticketing.IntegrationTests/Persistence/MigrationTests.cs`: migrate to `AddOrganizersAndAuditTrail`, insert events, apply `AddVenuesAndTicketTypes`, assert every event keeps every column value and has `venue_id IS NULL` (SC-205, FR-211, research R49); assert the constraints and indexes listed in data-model.md "Venue" and "TicketType" constraints and indexes, and `fk_events_venues_venue_id` with `ON DELETE SET NULL`, exist by name; hard-deleting an `events` row that has ticket types fails on `fk_ticket_types_events_event_id`
- [X] T010 [P] Extend `LayerDependencyTests` in `tests/Acme.Ticketing.ArchitectureTests/LayerDependencyTests.cs`: `NodaTime` is referenced only by Infrastructure, never by Domain, Application or Api (plan.md Constitution Check I, `TST-05`)

### Domain

- [X] T011 [P] Create `DomainConflictException` in `src/Acme.Ticketing.Domain/Common/DomainConflictException.cs`: a domain rule whose answer is 409 (data-model.md "Aggregate rules" #6)
- [X] T012 [P] Create `CountryCodes` (ISO 3166-1 alpha-2, 249 assigned codes, `TryNormalize`) in `src/Acme.Ticketing.Domain/Reference/CountryCodes.cs` (research R42; data-model.md `Venue.Country`)
- [X] T013 [P] Create `CurrencyCodes` (active ISO 4217 code → minor units, excluding funds, metals, `XDR`, `XTS`, `XXX`; `TryNormalize`, `HasValidScale(price, currency)`, `NormalizeScale(price, currency)`) in `src/Acme.Ticketing.Domain/Reference/CurrencyCodes.cs` (research R42, R43; data-model.md `TicketType.Currency`, `TicketType.Price`)
- [X] T014 Create `Venue : Entity, ITenantOwned, IAuditable` (`ItemType` = `venue`, length constants) with `Create(...)` and `Update(..., eventsOverNewCapacity)` in `src/Acme.Ticketing.Domain/Venues/Venue.cs`, throwing `DomainValidationException` with camelCase field keys (data-model.md `Venue.TenantId`, `Venue.Name`, `Venue.AddressLine1`, `Venue.AddressLine2`, `Venue.City`, `Venue.Region`, `Venue.PostalCode`, `Venue.Country`, `Venue.TimeZone`, `Venue.Capacity`; FR-206 message from data-model.md "Venue" domain behaviour)
- [X] T015 Create `TicketType : Entity, ITenantOwned, IAuditable` (`ItemType` = `ticket-type`, length constants) with `internal` create and update methods that apply the field rules and normalize the price scale, in `src/Acme.Ticketing.Domain/TicketTypes/TicketType.cs` (data-model.md `TicketType.TenantId`, `TicketType.EventId`, `TicketType.Name`, `TicketType.Description`, `TicketType.Price`, `TicketType.Currency`, `TicketType.Quantity`, `TicketType.SalesStartsAt`, `TicketType.SalesEndsAt`; data-model.md "`TicketType` field rules")
- [X] T016 Add to `src/Acme.Ticketing.Domain/Events/Event.cs` only the new shape: `VenueId` (`Guid?`), read-only `Venue` navigation, `TicketTypes` as a read-only collection over a private backing field, and computed `TicketsOffered` (`long`); `Create`/`Update` signatures and rules stay unchanged here (data-model.md `Event.VenueId`, `Event.Venue`, `Event.TicketTypes`, `Event.TicketsOffered`)

### Application

- [X] T017 [P] Create `ITimeZoneCatalog` (`bool TryGetCanonicalId(string? input, out string canonicalId)`) in `src/Acme.Ticketing.Application/Abstractions/ITimeZoneCatalog.cs` (data-model.md "Application abstractions", `Venue.TimeZone`)
- [X] T018 [P] Add `ExecuteInTransactionAsync(Func<CancellationToken, Task>, CancellationToken)` and the generic `Task<T>` overload to `src/Acme.Ticketing.Application/Abstractions/IUnitOfWork.cs` (data-model.md "Application abstractions", research R40)
- [X] T019 [P] Add `VenuesRead` `venues:read`, `VenuesWrite` `venues:write`, `TicketTypesRead` `ticket-types:read`, `TicketTypesWrite` `ticket-types:write` to `Permissions.All` in `src/Acme.Ticketing.Application/Identity/Permissions.cs` and the FR-220 columns to `src/Acme.Ticketing.Application/Identity/RolePermissions.cs` (data-model.md "Identity model (changes)"); `AuthorizationSetup` turns them into policies with no further change (research R38)

### Infrastructure

- [X] T020 [P] Create `NodaTimeZoneCatalog : ITimeZoneCatalog` over `DateTimeZoneProviders.Tzdb` (case-insensitive match, returns the database's spelling) in `src/Acme.Ticketing.Infrastructure/TimeZones/NodaTimeZoneCatalog.cs` and register it as a singleton in `src/Acme.Ticketing.Infrastructure/DependencyInjection.cs` (research R42)
- [X] T021 [P] Create `VenueConfiguration` in `src/Acme.Ticketing.Infrastructure/Persistence/Configurations/VenueConfiguration.cs`: table `venues`, `Id` `ValueGeneratedNever()` as in `EventConfiguration`, column types and lengths, the shadow `normalized_name` stored generated column (`HasComputedColumnSql("lower(name)", stored: true)`), every constraint and index in data-model.md "Venue" constraints and indexes, and the `Tenant` named query filter (no soft-delete filter) (data-model.md `Venue.TenantId`, `Venue.Name`, `Venue.NormalizedName`, `Venue.AddressLine1`, `Venue.AddressLine2`, `Venue.City`, `Venue.Region`, `Venue.PostalCode`, `Venue.Country`, `Venue.TimeZone`, `Venue.Capacity`; research R41)
- [X] T022 [P] Create `TicketTypeConfiguration` in `src/Acme.Ticketing.Infrastructure/Persistence/Configurations/TicketTypeConfiguration.cs`: table `ticket_types`, `Id` `ValueGeneratedNever()` as in `EventConfiguration` (a ticket type added through `Event.TicketTypes` with a key already set must be inserted, not updated), `price` as unconstrained `numeric`, `currency` as `char(3)`, the shadow `normalized_name` generated column, every constraint and index in data-model.md "TicketType" constraints and indexes, and the `Tenant` named query filter (data-model.md `TicketType.TenantId`, `TicketType.EventId`, `TicketType.Name`, `TicketType.NormalizedName`, `TicketType.Description`, `TicketType.Price`, `TicketType.Currency`, `TicketType.Quantity`, `TicketType.SalesStartsAt`, `TicketType.SalesEndsAt`; research R41, R43)
- [X] T023 Update `src/Acme.Ticketing.Infrastructure/Persistence/Configurations/EventConfiguration.cs`: optional `Venue` navigation with `fk_events_venues_venue_id` `ON DELETE SET NULL`, index `ix_events_tenant_id_venue_id`, the `TicketTypes` backing-field navigation with `fk_ticket_types_events_event_id` and `DeleteBehavior.ClientCascade` (database `NO ACTION`, so removing a ticket type from the collection deletes it), `TicketsOffered` ignored; add `DbSet<Venue>` and `DbSet<TicketType>` to `src/Acme.Ticketing.Infrastructure/Persistence/TicketingDbContext.cs` (data-model.md `Event.VenueId`, `Event.Venue`, `Event.TicketTypes`, `Event.TicketsOffered`; research R44)
- [X] T024 Update `src/Acme.Ticketing.Infrastructure/Persistence/Repositories/UnitOfWork.cs`: implement `ExecuteInTransactionAsync` (read committed, forwards `CancellationToken`, rolls back on exception, reuses an ambient transaction); map unique violations by constraint name (`ux_venues_tenant_id_normalized_name`, `ux_ticket_types_event_id_normalized_name`) to the specific `ConflictException` detail and keep the 001 generic message otherwise; map `foreign_key_violation` to `ConflictException` (research R40, R41, FR-225)
- [X] T025 Generate migration `AddVenuesAndTicketTypes` in `src/Acme.Ticketing.Infrastructure/Persistence/Migrations/` with `dotnet ef migrations add`; check that it is additive (new tables, nullable `events.venue_id` with no default, FK and index), that provider-specific SQL (`scale()`, regex check, generated columns) sits only here and in the configurations (`DAT-02`), and that `dotnet ef migrations has-pending-model-changes` is clean (research R49)

### Api

- [X] T026 Map `DomainConflictException` to 409 ProblemDetails with its message as `detail` in `src/Acme.Ticketing.Api/Infrastructure/GlobalExceptionHandler.cs`, the same way as `ConflictException` (research R41, `API-07`)

### Test harness

- [X] T027 Update `tests/Acme.Ticketing.IntegrationTests/Infrastructure/TestData.cs`: `InsertVenueAsync(tenantId, name, capacity, …)`, `InsertTicketTypeAsync(eventId, tenantId, name, price, currency, quantity, …)`, `SetEventVenueAsync(eventId, venueId)` and `ReadTicketsOfferedAsync(eventId)` with raw SQL, so stories can build state without each other's endpoints; confirm `ApiFactory.ResetDatabaseAsync` clears `venues` and `ticket_types` (Respawn order with the non-cascading FKs) in `tests/Acme.Ticketing.IntegrationTests/Infrastructure/ApiFactory.cs`
- [X] T028 Run the full suite (`dotnet test -c Release --filter "Category!=Performance"`): every feature 001 and 002 test and T002–T010 must pass against the new schema before any story starts

**Checkpoint**: Schema migrated, events unchanged with no venue, new permissions exist, conflicts map to 409.

---

## Phase 3: User Story 1 - Organizers keep a list of their venues (Priority: P1) 🎯 MVP

**Goal**: Organizer users create, fetch, list, update and delete their own venues (`/api/v1/venues`).

**Independent Test**: As a user who manages venues, create, fetch, list (with filters and sorting), update and delete venues; as a user of a second organizer, check that none of the first organizer's venues can be seen or changed (spec US1).

### Tests for User Story 1 ⚠️ write first, confirm they fail

- [X] T029 [P] [US1] Create `VenueServiceTestBase`, `VenueServiceCreateGetTests`, `VenueServiceListTests` and `VenueServiceUpdateDeleteTests` in `tests/Acme.Ticketing.UnitTests/Application/Venues/` with NSubstitute repositories, a fake `ITimeZoneCatalog` and a pass-through `ExecuteInTransactionAsync`: time zone resolved to canonical before `Venue.Create`; duplicate name → `ConflictException`; not found → `NotFoundException`; stale version → `ConflictException`; update and delete lock the venue exclusively inside the transaction before reading; `CountOverCapacityAsync` is called only when capacity decreases; delete with `CountAtVenueAsync > 0` → `ConflictException` with the in-use message (plan.md "Key design notes", research R45)
- [X] T030 [P] [US1] Create `CreateVenueTests` in `tests/Acme.Ticketing.IntegrationTests/Venues/CreateVenueTests.cs`: US1-1 (201, `Location`, version 1, `DE` and `Europe/Berlin` normalized, no `tenantId` in the body), US1-4 (` main hall ` vs `Main Hall` → 409 with the contract detail), US1-7 (each invalid field its own `errors` key), two parallel creates with the same name → one 201 and one 409 (`contracts/venues-api.md` "Create")
- [X] T031 [P] [US1] Create `GetVenueTests` in `tests/Acme.Ticketing.IntegrationTests/Venues/GetVenueTests.cs`: 200 with every field of `VenueResponse`; unknown, malformed and other-organizer IDs → 404 (`contracts/venues-api.md` "Get")
- [X] T032 [P] [US1] Create `ListVenuesTests` in `tests/Acme.Ticketing.IntegrationTests/Venues/ListVenuesTests.cs`: US1-2 default order name ascending, `name` contains (any case), `city` exact (any case), `country` (any case), each `sort` field both directions with `id` tie-break, page beyond the last → empty with correct `meta`, `pageSize` 0 and 101, unknown parameter and `sort=capacity` → 400 naming it (`contracts/venues-api.md` "List", FR-205)
- [X] T033 [P] [US1] Create `UpdateVenueTests` in `tests/Acme.Ticketing.IntegrationTests/Venues/UpdateVenueTests.cs`: US1-3 (new version; stale → 409 and nothing changed), rename onto another venue's name → 409, no-change update → new version, missing `version` → 400, capacity lowered below an event's tickets offered (state from `TestData`) → 400 `errors.capacity` with the count, a deleted event over capacity is ignored, raising always allowed (`contracts/venues-api.md` "Update", FR-206)
- [X] T034 [P] [US1] Create `DeleteVenueTests` in `tests/Acme.Ticketing.IntegrationTests/Venues/DeleteVenueTests.cs`: US1-5 (204, then 404), US1-6 (used by a current event → 409 with the count, venue kept), a venue used only by a soft-deleted event → 204 and that event's `venue_id` is `NULL` (`contracts/venues-api.md` "Delete", research R44, R45)
- [X] T035 [P] [US1] Create `VenuesOpenApiTests` in `tests/Acme.Ticketing.IntegrationTests/OpenApi/VenuesOpenApiTests.cs`: the five operations exist with their request and response schemas, 400/401/403/404/409 responses, the permission text, and 405 + `Allow` for other methods (`contracts/venues-api.md`, `API-03`, `API-15`)

### Implementation for User Story 1

- [X] T036 [P] [US1] Create `CreateVenueCommand`, `UpdateVenueCommand`, `VenueResponse` in `src/Acme.Ticketing.Application/Venues/VenueModels.cs` and `ListVenuesQuery` with `VenueSortField` in `src/Acme.Ticketing.Application/Venues/ListVenuesQuery.cs` (data-model.md "Commands, queries and responses")
- [X] T037 [P] [US1] Create `IVenueRepository : IRepository<Venue>` with `LockAsync(id, exclusive, ct)`, `NameExistsAsync(name, exceptId, ct)` and `SearchAsync(ListVenuesQuery, ct)` in `src/Acme.Ticketing.Application/Venues/IVenueRepository.cs`; add `CountAtVenueAsync(venueId, ct)` and `CountOverCapacityAsync(venueId, capacity, ct)` to `src/Acme.Ticketing.Application/Events/IEventRepository.cs` (data-model.md "Application abstractions")
- [X] T038 [P] [US1] Create the Mapperly `VenueMapper` (entity → `VenueResponse`, no `TenantId`) in `src/Acme.Ticketing.Application/Venues/VenueMapper.cs` (`API-08`)
- [X] T039 [US1] Create `IVenueService` / `VenueService` in `src/Acme.Ticketing.Application/Venues/VenueService.cs` with `CreateAsync`, `GetAsync`, `ListAsync`, `UpdateAsync`, `DeleteAsync` following plan.md "Key design notes" (venue update and delete under an exclusive lock in `ExecuteInTransactionAsync`, version check, name check, capacity-decrease count, in-use count with the 409 detail from `contracts/venues-api.md`); register it in `src/Acme.Ticketing.Application/DependencyInjection.cs` (depends on T036–T038)
- [X] T040 [US1] Create `VenueRepository` in `src/Acme.Ticketing.Infrastructure/Persistence/Repositories/VenueRepository.cs`: `LockAsync` as raw `SELECT 1 … FOR UPDATE` / `FOR SHARE` naming `tenant_id = @tenant` from `ITenantContext` explicitly (plan.md Complexity Tracking); `NameExistsAsync` comparing `normalized_name` with the trimmed, lower-cased input, so `ux_venues_tenant_id_normalized_name` is used; `SearchAsync` with filters, sorts and `id` tie-break, count then `SkipWithin` then page like `EventRepository.SearchAsync` (research R47); register it in `src/Acme.Ticketing.Infrastructure/DependencyInjection.cs`
- [X] T041 [US1] Implement `CountAtVenueAsync` (current events only, through the normal filters) and `CountOverCapacityAsync` (current events at the venue whose summed ticket type quantities exceed the capacity) in `src/Acme.Ticketing.Infrastructure/Persistence/Repositories/EventRepository.cs` (research R45)
- [X] T042 [P] [US1] Create `CreateVenueRequest`, `UpdateVenueRequest`, `ListVenuesRequest` with their FluentValidation validators in `src/Acme.Ticketing.Api/Contracts/Venues/` (nullable members; `timeZone` checked through `ITimeZoneCatalog`, `country` through `CountryCodes`; data-model.md "Request validation" rows for venues; data-model.md `Venue.Name`, `Venue.AddressLine1`, `Venue.AddressLine2`, `Venue.City`, `Venue.Region`, `Venue.PostalCode`, `Venue.Country`, `Venue.TimeZone`, `Venue.Capacity`)
- [X] T043 [P] [US1] Create the Mapperly `VenuesApiMapper` (requests → commands and query, `sort` parsing) in `src/Acme.Ticketing.Api/Mapping/VenuesApiMapper.cs`
- [X] T044 [US1] Create `VenuesController` in `src/Acme.Ticketing.Api/Controllers/V1/VenuesController.cs` at `api/v1/venues`: five actions with `[Authorize(Policy = Permissions.VenuesRead / VenuesWrite)]`, `[AllowedQueryParameters("page", "pageSize", "name", "city", "country", "sort")]` on the list, 201 + `Location`, 204 delete, `ProducesResponseType` for every outcome in `contracts/venues-api.md` (depends on T039, T042, T043)
- [X] T045 [US1] Add venue create, get, list, update and delete requests to `src/Acme.Ticketing.Api/Acme.Ticketing.Api.http`

**Checkpoint**: T029–T035 pass; quickstart.md §3 works by hand.

---

## Phase 4: User Story 2 - Organizers say where each event takes place (Priority: P1)

**Goal**: Events take an optional venue on create and update, show it in responses, and can be listed by venue; moving an event never overfills a venue.

**Independent Test**: Create an event with a venue, change its venue, remove its venue, and list events filtered by venue; try to attach another organizer's venue (spec US2).

### Tests for User Story 2 ⚠️ write first, confirm they fail

- [X] T046 [P] [US2] Create `EventVenueTests` in `tests/Acme.Ticketing.UnitTests/Domain/Events/EventVenueTests.cs`: `Create` with and without a venue sets `VenueId`; `Update` to a venue whose capacity is below `TicketsOffered` throws on `venueId` with the data-model.md message (FR-210); `Update` with `endsAt` before a ticket type's `SalesEndsAt` throws on `endsAt` naming the ticket type (FR-217); `Update` with `endsAt` at or before a start-only ticket type's `SalesStartsAt` throws on `endsAt` with the sales-start message (FR-217); `Update` with `null` removes the venue; the 001 rules still hold; update `tests/Acme.Ticketing.UnitTests/Domain/Events/EventCreateTests.cs` and `EventUpdateTests.cs` to the new signatures
- [X] T047 [P] [US2] Update `EventServiceTestBase`, `EventServiceCreateGetTests` and `EventServiceUpdateTests` in `tests/Acme.Ticketing.UnitTests/Application/Events/`: create with a venue runs inside `ExecuteInTransactionAsync` and takes a shared venue lock before loading the venue; a missing venue → `DomainValidationException` on `venueId` "Venue not found."; update runs inside `ExecuteInTransactionAsync` and locks the event, then the new venue (shared), both before `GetForChangeAsync`; a missing venue is reported only after the version check; stale version still → `ConflictException`; `events.Update` is called for the root only (research R40, R44)
- [X] T048 [P] [US2] Create `EventVenueTests` in `tests/Acme.Ticketing.IntegrationTests/Events/EventVenueTests.cs`: US2-1 (create and update with a venue; get and list show `venue: {id, name}`), US2-2 (update without `venueId` → `venue: null`), US2-3 (unknown and other-organizer venue → identical 400 `errors.venueId`, nothing saved), US2-4 (`?venueId=` filter; unknown venue → empty list), US2-5 (events inserted without a venue show `venue: null`), US2-6 (ticket types offering 800 from `TestData`, move to capacity 500 → 400, old venue kept), FR-217 (`endsAt` before a sales end, or at or before a start-only sales start → 400 `errors.endsAt`) (`contracts/events-api-changes.md`)
- [X] T049 [P] [US2] Extend `EventsOpenApiTests` in `tests/Acme.Ticketing.IntegrationTests/OpenApi/EventsOpenApiTests.cs`: `venueId` on create and update requests and on the list query, `venue` (nullable `{id, name}`) on `EventResponse`, no other schema change (FR-209)

### Implementation for User Story 2

- [X] T050 [US2] Change `Event.Create(title, description, startsAt, endsAt, venue, now)` and `Event.Update(title, description, startsAt, endsAt, venue, now)` in `src/Acme.Ticketing.Domain/Events/Event.cs`: set `VenueId`, check FR-210 and both FR-217 cases against the loaded `TicketTypes` (data-model.md "Changes to Event" `Create` / `Update` rows; data-model.md `Event.VenueId`); update the callers in `src/Acme.Ticketing.Infrastructure/Persistence/Seeding/DevDataSeeder.cs` and `src/Acme.Ticketing.Application/Events/EventService.cs` to pass `null` for now so the solution keeps building (T053 wires the venue into `EventService`, T085 assigns venues in the seeder)
- [X] T051 [P] [US2] Add `VenueId?` to `CreateEventCommand` / `UpdateEventCommand` and `Venue: EventVenueResponse?` (`Id`, `Name`) to `EventResponse` in `src/Acme.Ticketing.Application/Events/EventModels.cs`; `VenueId?` to `src/Acme.Ticketing.Application/Events/ListEventsQuery.cs`; project `{ Id, Name }` in `src/Acme.Ticketing.Application/Events/EventMapper.cs` (data-model.md "Commands, queries and responses")
- [X] T052 [US2] Add `LockAsync(eventId, ct)` and `GetForChangeAsync(id, ct)` to `src/Acme.Ticketing.Application/Events/IEventRepository.cs`; in `src/Acme.Ticketing.Infrastructure/Persistence/Repositories/EventRepository.cs` implement `LockAsync` as raw `SELECT venue_id … FOR UPDATE` naming `tenant_id` and `is_deleted = false` explicitly, returning `EventLock(VenueId)` or `null` (add the `EventLock` record in `src/Acme.Ticketing.Application/Events/EventLock.cs`), `GetForChangeAsync` as a tracked load with `Venue` and `TicketTypes`, `Include(e => e.Venue)` on get and search, the `VenueId` filter in `SearchAsync`, and an `Update` override that marks only the root entry `Modified` (research R39, R40, plan.md Complexity Tracking)
- [X] T053 [US2] Update `src/Acme.Ticketing.Application/Events/EventService.cs`: create with a venue runs in `ExecuteInTransactionAsync`: venue shared lock (`IVenueRepository.LockAsync`, missing → 400 `venueId` "Venue not found.") → load the venue → `Event.Create(…, venue, now)` → save; create without a venue keeps the 001 path; update runs in `ExecuteInTransactionAsync` with event lock → new venue shared lock → `GetForChangeAsync` → version check → venue missing → 400 → `event.Update(…, venue, now)` → save; responses include the venue (plan.md "Key design notes" event create and update paths) (depends on T050–T052)
- [X] T054 [US2] Add optional `venueId` to `src/Acme.Ticketing.Api/Contracts/Events/CreateEventRequest.cs`, `UpdateEventRequest.cs` and `ListEventsRequest.cs` (data-model.md "Request validation" event rows); map it in `src/Acme.Ticketing.Api/Mapping/EventsApiMapper.cs`; add `venueId` to the list's `AllowedQueryParameters` in `src/Acme.Ticketing.Api/Controllers/V1/EventsController.cs` (`contracts/events-api-changes.md` "List")
- [X] T055 [US2] Add event requests with `venueId` and the `?venueId=` filter to `src/Acme.Ticketing.Api/Acme.Ticketing.Api.http`; run the 001 and 002 event tests (`FullyQualifiedName~Events`) and confirm they still pass with `venue` added to the response

**Checkpoint**: T046–T049 pass; quickstart.md §2 (first two requests) and the event rows of §4 work by hand.

---

## Phase 5: User Story 3 - Organizers define the tickets on sale for an event (Priority: P1)

**Goal**: Ticket types under `/api/v1/events/{eventId}/ticket-types`, with every event-level rule enforced by the `Event` aggregate and the capacity rule held under concurrency.

**Independent Test**: For one event, create, fetch, list, update and delete ticket types; check the rules on price, currency, quantity, sales period and venue capacity; check that ticket types of another organizer's event cannot be reached (spec US3).

### Tests for User Story 3 ⚠️ write first, confirm they fail

- [X] T056 [P] [US3] Create `EventTicketTypeTests` in `tests/Acme.Ticketing.UnitTests/Domain/Events/EventTicketTypeTests.cs`: each of data-model.md "Aggregate rules" #1–#7 with its field key and message, the check order (first failure wins), update excluding the edited ticket type from the sum and name check, the 50 limit on create only, currency freed after the last removal, unknown ID → `null` / `false`, and the event's `Version`, `UpdatedAt` and `UpdatedBy` unchanged by add, update and remove (FR-213)
- [X] T057 [P] [US3] Create `TicketTypeServiceTestBase`, `TicketTypeServiceCreateGetTests`, `TicketTypeServiceListTests` and `TicketTypeServiceUpdateDeleteTests` in `tests/Acme.Ticketing.UnitTests/Application/TicketTypes/`: every write runs in `ExecuteInTransactionAsync` and locks the event, then the venue whose ID the event lock returned (shared, if set), before `GetForChangeAsync` (assert the call order with `Received.InOrder`); event lock returning `null` → `NotFoundException`; unknown ticket type in the event → `NotFoundException`; stale version → `ConflictException` with the contract detail, raised before any aggregate rule (a stale version on an ended event gives 409, not 400); `events.Update` is never called with ticket types marked modified; update calls `ticketTypes.MarkUpdated` exactly once, with the updated ticket type (research R39, R40)
- [X] T058 [P] [US3] Create `CreateTicketTypeTests` in `tests/Acme.Ticketing.IntegrationTests/TicketTypes/CreateTicketTypeTests.cs`: US3-1 (201, `Location`, price `25.00`, currency upper-cased), US3-3 (capacity message with numbers), US3-4 (no venue → no capacity limit), US3-5 (currency), US3-6 (sales period), US3-7 (name clash → 409; same name on another event allowed), US3-12 (ended event → 400 `errors.eventId`, using `FakeTimeProvider`), 51st ticket type → 400, `10.005` EUR and `10.5` JPY → 400 `errors.price`, event `version` unchanged (`contracts/ticket-types-api.md` "Create")
- [X] T059 [P] [US3] Create `GetTicketTypeTests` in `tests/Acme.Ticketing.IntegrationTests/TicketTypes/GetTicketTypeTests.cs`: 200 with every field; US3-10 (other organizer's or deleted event → 404), US3-11 (ticket type of event A through event B → 404), still 200 after the event has ended (`contracts/ticket-types-api.md` "Get")
- [X] T060 [P] [US3] Create `ListTicketTypesTests` in `tests/Acme.Ticketing.IntegrationTests/TicketTypes/ListTicketTypesTests.cs`: US3-2 (only that event's, price ascending by default), each `sort` both directions with `id` tie-break and `null` sales starts last ascending / first descending, `meta.ticketsOffered` over all pages, page beyond the last, unknown parameter → 400 (`contracts/ticket-types-api.md` "List", FR-218)
- [X] T061 [P] [US3] Create `UpdateTicketTypeTests` in `tests/Acme.Ticketing.IntegrationTests/TicketTypes/UpdateTicketTypeTests.cs`: new version, US3-8 (stale → 409, nothing changed), raising quantity over capacity → 400 with the numbers, rename onto another name → 409, currency change while other ticket types exist → 400, ended event → 400, an update that changes nothing → 200 with a new version, event `version` unchanged (`contracts/ticket-types-api.md` "Update")
- [X] T062 [P] [US3] Create `DeleteTicketTypeTests` in `tests/Acme.Ticketing.IntegrationTests/TicketTypes/DeleteTicketTypeTests.cs`: US3-9 (204, `ticketsOffered` drops by its quantity, then 404), deleting the last ticket type frees the currency, ended event → 400, already deleted → 404 (`contracts/ticket-types-api.md` "Delete")
- [X] T063 [P] [US3] Create `CapacityConcurrencyTests` in `tests/Acme.Ticketing.IntegrationTests/TicketTypes/CapacityConcurrencyTests.cs`: 50 repetitions each of (a) two parallel creates that together exceed capacity → one 201, one 400 capacity error; (b) a parallel create and venue capacity decrease; (c) a parallel event venue move and quantity increase; after each repetition `TestData.ReadTicketsOfferedAsync` ≤ capacity, and every refusal is a 400 (never 409 or 500) with the capacity error of its own operation: ticket type create or update → `errors.quantity` "The venue holds … this change would offer …"; venue capacity decrease → `errors.capacity` "{n} event(s) at this venue offer more tickets than the new capacity."; event venue move → `errors.venueId` "The event offers {n} tickets but the venue holds {capacity}." (SC-203, FR-216, research R50)
- [X] T064 [P] [US3] Create `TicketTypesOpenApiTests` in `tests/Acme.Ticketing.IntegrationTests/OpenApi/TicketTypesOpenApiTests.cs`: the five nested operations with schemas, `price` as a number, 400/401/403/404/409 responses, permission text, `meta.ticketsOffered` on the list, 405 + `Allow` (`contracts/ticket-types-api.md`)

### Implementation for User Story 3

- [X] T065 [US3] Add `AddTicketType(...)`, `UpdateTicketType(ticketTypeId, ...)` and `RemoveTicketType(ticketTypeId, now)` to `src/Acme.Ticketing.Domain/Events/Event.cs`, applying data-model.md "Aggregate rules" #1–#7 in order (throwing `DomainConflictException` for #6) and leaving the event's own fields untouched (data-model.md "Changes to Event" `AddTicketType` / `UpdateTicketType` / `RemoveTicketType` rows; data-model.md `TicketType.Name`, `TicketType.Currency`, `TicketType.Quantity`, `TicketType.SalesStartsAt`, `TicketType.SalesEndsAt` for the cross-row narrowing)
- [X] T066 [P] [US3] Create `CreateTicketTypeCommand`, `UpdateTicketTypeCommand`, `TicketTypeResponse` in `src/Acme.Ticketing.Application/TicketTypes/TicketTypeModels.cs` and `ListTicketTypesQuery` with `TicketTypeSortField` in `src/Acme.Ticketing.Application/TicketTypes/ListTicketTypesQuery.cs` (data-model.md "Commands, queries and responses")
- [X] T067 [P] [US3] Create `ITicketTypeRepository` with `GetAsync(eventId, id, ct)` (untracked) and `SearchAsync(ListTicketTypesQuery, ct) → (Items, TotalCount, TicketsOffered)` and `MarkUpdated(TicketType)` in `src/Acme.Ticketing.Application/TicketTypes/ITicketTypeRepository.cs` (data-model.md "Application abstractions")
- [X] T068 [P] [US3] Add optional `IReadOnlyDictionary<string, object>? Extra` to `PagedResult<T>` (kept by `Map`) and `IPagedResult` in `src/Acme.Ticketing.Application/Common/PagedResult.cs` (research R47)
- [X] T069 [P] [US3] Create the Mapperly `TicketTypeMapper` (entity → `TicketTypeResponse`, no `TenantId`) in `src/Acme.Ticketing.Application/TicketTypes/TicketTypeMapper.cs`
- [X] T070 [US3] Create `ITicketTypeService` / `TicketTypeService` in `src/Acme.Ticketing.Application/TicketTypes/TicketTypeService.cs`: reads check the event exists through the filtered event repository, then load by `(eventId, id)`; writes follow plan.md "Key design notes" ticket type path (transaction, event lock → venue shared lock using the returned `venueId` → `GetForChangeAsync` → ticket type not in the event → `NotFoundException` → update: stale `version` → `ConflictException` with the contract detail → aggregate method → update: `MarkUpdated` → save); the list sets `Extra["ticketsOffered"]`; register it in `src/Acme.Ticketing.Application/DependencyInjection.cs` (depends on T065–T069)
- [X] T071 [US3] Create `TicketTypeRepository` in `src/Acme.Ticketing.Infrastructure/Persistence/Repositories/TicketTypeRepository.cs` (`GetAsync`, `SearchAsync` with sorts, `id` tie-break, `null` ordering, and the event's quantity sum; `MarkUpdated` sets `Entry(ticketType).State = Modified` for that entry only) and register it in `src/Acme.Ticketing.Infrastructure/DependencyInjection.cs` (research R47)
- [X] T072 [US3] Write `PagedResult.Extra` into `meta` as JSON extension data in `src/Acme.Ticketing.Api/Infrastructure/Envelope.cs` (`EnvelopeMeta`) and copy it in `src/Acme.Ticketing.Api/Infrastructure/EnvelopeResultFilter.cs`; other lists unchanged (research R47, `API-05`)
- [X] T073 [P] [US3] Create `CreateTicketTypeRequest`, `UpdateTicketTypeRequest`, `ListTicketTypesRequest` with FluentValidation validators in `src/Acme.Ticketing.Api/Contracts/TicketTypes/` (price decimals checked with `CurrencyCodes` when the currency is known; sales times through the strict 001 converter; data-model.md "Request validation" ticket type rows; data-model.md `TicketType.Name`, `TicketType.Description`, `TicketType.Price`, `TicketType.Currency`, `TicketType.Quantity`, `TicketType.SalesStartsAt`, `TicketType.SalesEndsAt`)
- [X] T074 [P] [US3] Create the Mapperly `TicketTypesApiMapper` in `src/Acme.Ticketing.Api/Mapping/TicketTypesApiMapper.cs`
- [X] T075 [US3] Create `TicketTypesController` in `src/Acme.Ticketing.Api/Controllers/V1/TicketTypesController.cs` at `api/v1/events/{eventId:guid}/ticket-types`: five actions with `[Authorize(Policy = Permissions.TicketTypesRead / TicketTypesWrite)]`, `[AllowedQueryParameters("page", "pageSize", "sort")]` on the list, 201 + `Location`, 204 delete, `ProducesResponseType` for every outcome in `contracts/ticket-types-api.md` (depends on T070, T072–T074)
- [X] T076 [US3] Add ticket type create, get, list, update and delete requests to `src/Acme.Ticketing.Api/Acme.Ticketing.Api.http`

**Checkpoint**: T056–T064 pass; quickstart.md §2 and §4 work by hand.

---

## Phase 6: User Story 4 - Roles, isolation and the audit trail cover venues and ticket types (Priority: P2)

**Goal**: Prove that the 002 rules cover every new operation: 401 → 403 → 404 order, the FR-220 role table, organizer isolation, and one audit record per change including price changes.

**Independent Test**: Run the role, isolation and "not authenticated" checks for every new operation; create, update and delete a venue and a ticket type and check the audit records, including the old and new price (spec US4).

### Tests for User Story 4 ⚠️ write first, confirm they fail

- [X] T077 [P] [US4] Extend `AuthorizationMatrixTests` in `tests/Acme.Ticketing.IntegrationTests/Security/AuthorizationMatrixTests.cs`: the expected permission for each of the 10 new routes, so the enumerated matrix checks 401 without a token, 403 without the permission (also for unknown IDs) and 404 for another organizer's venue, event or ticket type (US4-2, FR-221, SC-202)
- [X] T078 [P] [US4] Extend `RolePermissionTests` in `tests/Acme.Ticketing.IntegrationTests/Security/RolePermissionTests.cs` with every row of `contracts/permissions-and-audit.md` "Permissions per new operation" for the three roles (US4-1), and `door-staff` still unable to set an event's venue
- [X] T079 [P] [US4] Extend `TenantIsolationTests` in `tests/Acme.Ticketing.IntegrationTests/Security/TenantIsolationTests.cs`: organizer B cannot get, list (`meta.totalCount`), update or delete A's venues; cannot list, get, create, update or delete ticket types of A's events; cannot attach A's venue to its event (400 "Venue not found."); `?venueId=` with A's venue returns nothing (SC-201). Row locks (plan.md Complexity Tracking): inside an open transaction scoped to organizer B, `IEventRepository.LockAsync` on A's event and on a soft-deleted event of B returns `null`, and `IVenueRepository.LockAsync` on A's venue (shared and exclusive) reports "not found". While that transaction is still open, an A-scoped `LockAsync` on the same event and venue in a second scope completes within 2 s, which shows that B's calls took no lock.
- [X] T080 [P] [US4] Extend `AuditTrailTests` in `tests/Acme.Ticketing.IntegrationTests/Audit/AuditTrailTests.cs`: exactly one `venue.created|updated|deleted` and `ticket-type.created|updated|deleted` record per success with actor, time and correlation ID; US4-3 price change `"25.00"` → `"30.00"`; currency and quantity changes listed; a ticket type update that changes nothing writes one `ticket-type.updated` with an empty change list; `event.updated` with a `venueId` change (FR-223); no event record for ticket type changes; no record for refused changes (400, 409, capacity); soft-deleting an event writes only `event.deleted` (US4-3, US4-4, SC-204)
- [X] T081 [P] [US4] Extend `ListAuditRecordsTests` in `tests/Acme.Ticketing.IntegrationTests/Audit/ListAuditRecordsTests.cs`: `?itemType=venue&itemId=` and `?itemType=ticket-type&itemId=` return the full history newest first, including after the item was deleted (US4-5)

### Implementation for User Story 4

- [X] T082 [US4] List `venue` and `ticket-type` as `itemType` values in the OpenAPI description of the audit list (`src/Acme.Ticketing.Api/Contracts/AuditRecords/ListAuditRecordsRequest.cs` and `src/Acme.Ticketing.Api/Controllers/V1/AuditRecordsController.cs`), with no change to its rules (`contracts/permissions-and-audit.md` "Audit records", research R48)
- [X] T083 [US4] Run T077–T081 and fix every gap they expose in the code from US1–US3 (for example a missing policy, a lock query without `tenant_id`, an entity entry marked `Modified` that writes a false `ticket-type.updated`, or a price whose scale makes an unchanged value look changed); record each fix in the task's commit

**Checkpoint**: T077–T081 pass; quickstart.md §5 and §6 work by hand.

---

## Phase 7: Polish & Cross-Cutting Concerns

**Purpose**: Sample data, performance, documentation, compliance report and the full validation run.

- [X] T084 [P] Extend `DevDataSeederTests` in `tests/Acme.Ticketing.IntegrationTests/Persistence/DevDataSeederTests.cs`: the four venues from data-model.md "Seed data", every sample event with a default-organizer venue and two or three EUR ticket types within capacity, a second run adds nothing, an event that already has a venue keeps it, a sample event that has ended (inserted through `TestData` with past times under a sample ID) gets a venue but no ticket types and the seeder does not throw, and nothing is seeded outside Development and Testing (FR-226, `DAT-06`)
- [X] T085 Update `src/Acme.Ticketing.Infrastructure/Persistence/Seeding/DevDataSeeder.cs`: fixed IDs; insert missing venues through `Venue.Create` (`A03`); give each sample event a venue only if it has none (through `event.Update` with the event's own fields unchanged) and add its ticket types through `Event.AddTicketType` only if the event has not ended and their IDs are missing, in the default organizer's scope (research R49; data-model.md "Seed data")
- [X] T086 [P] Create `VenuesAndTicketTypesPerformanceTests` (`Category=Performance`) in `tests/Acme.Ticketing.IntegrationTests/Performance/VenuesAndTicketTypesPerformanceTests.cs`: 1 000 venues and 200 events × 50 ticket types for one organizer, 200 requests each for venue list, venue get, ticket type list and ticket type get, p95 < 1 s (SC-206, research R50)
- [X] T087 [P] Create ADRs `docs/adr/0015-capacity-row-locks.md` (research R40, R45) and `docs/adr/0016-reference-data-and-money.md` (research R42, R43), each with context, decision, alternatives and consequences, and add them to `docs/adr/README.md` (`DEL-05`)
- [X] T088 [P] Update `docs/architecture.md`: Venues and TicketTypes modules, the `Event` aggregate owning ticket types, the lock order table in the write path, the root-only `Update`, and the cache seam for `INT-04` (plan.md "Key design notes", research R51)
- [X] T089 [P] Update `README.md`: the four new permissions in the role table, the new routes, and the NodaTime dependency for time zones (research R51)
- [X] T090 Update `docs/compliance-report.md`: add the feature 003 evidence (implementing files and covering tests) to `API-01`, `API-04`, `API-05`, `API-09`, `API-14`, `API-15`, `DAT-01`, `DAT-04`, `DAT-05`, `SEC-02`, `SEC-06`, `SEC-07`, `TST-03`, `TST-04`, `DEL-05`, `OPS-04`; update test counts and coverage; add a "Verification results (feature 003)" section with the SC-203 and SC-206 results (plan.md "Checklist items exercised by this feature")
- [X] T091 Run quickstart.md §9: `dotnet restore --locked-mode`, `dotnet format --verify-no-changes`, `dotnet build -c Release` (0 warnings), `dotnet test` with coverage (CI filter) and the coverage report (Domain + Application ≥ 80 %), `has-pending-model-changes` clean, the architecture tests, and `--filter "Category=Performance"`; record the results in `docs/compliance-report.md` and fix anything that fails
- [X] T092 Run quickstart.md §1–§8 and §10 (container time zone check) by hand against a local Development instance, confirm SC-207 (a sellable event in 4 requests), and record the outcome in `docs/compliance-report.md`

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: none.
- **Foundational (Phase 2)**: depends on Setup; blocks every story. Inside it: T011–T013 before T014–T015; T014–T015 before T016; Domain before T021–T023; T021–T024 before T025; T027 after T025; T028 last.
- **US1 (Phase 3)**: depends on Foundational.
- **US2 (Phase 4)**: depends on US1 (`IVenueRepository.LockAsync`, venues to attach).
- **US3 (Phase 5)**: depends on US2 (`IEventRepository.LockAsync`, `GetForChangeAsync`, root-only `Update`, and the event venue that drives the capacity check).
- **US4 (Phase 6)**: depends on US1–US3 (it checks their operations).
- **Polish (Phase 7)**: depends on all stories. T085 needs T050 and T065.

### User Story Dependency Graph

```text
Setup → Foundational → US1 (P1) → US2 (P1) → US3 (P1) → US4 (P2) → Polish
```

The three P1 stories are sequential because each reuses the previous story's locks and data; their tests still build state through `TestData` so each story is verified on its own.

### Within Each User Story

- Tests first; confirm they fail.
- Domain → Application → Infrastructure → Api, then `.http` and docs.
- Shared files are edited in sequence: `src/Acme.Ticketing.Domain/Events/Event.cs` (T016, T050, T065), `src/Acme.Ticketing.Application/Events/IEventRepository.cs` (T037, T052), `src/Acme.Ticketing.Infrastructure/Persistence/Repositories/EventRepository.cs` (T041, T052), `src/Acme.Ticketing.Infrastructure/Persistence/Seeding/DevDataSeeder.cs` (T050, T085), the layer `DependencyInjection.cs` files, `Acme.Ticketing.Api.http` and `TestData.cs`, so those tasks are not [P] against each other.

### Parallel Opportunities

- Foundational: T002–T010 tests together; T011–T013 together; T017–T019 together; T020–T022 together.
- US1: T029–T035 tests together; T036–T038 together; T042 and T043 alongside T039–T041.
- US2: T046–T049 tests together; T051 alongside T050.
- US3: T056–T064 tests together; T066–T069 together; T073 and T074 alongside T070–T072.
- US4: T077–T081 tests together.
- Polish: T084, T086–T089 together.

---

## Parallel Example: User Story 3

```bash
# Tests first, all at once:
Task: "EventTicketTypeTests in tests/Acme.Ticketing.UnitTests/Domain/Events/EventTicketTypeTests.cs"
Task: "TicketTypeService*Tests in tests/Acme.Ticketing.UnitTests/Application/TicketTypes/"
Task: "CreateTicketTypeTests in tests/Acme.Ticketing.IntegrationTests/TicketTypes/CreateTicketTypeTests.cs"
Task: "ListTicketTypesTests in tests/Acme.Ticketing.IntegrationTests/TicketTypes/ListTicketTypesTests.cs"
Task: "CapacityConcurrencyTests in tests/Acme.Ticketing.IntegrationTests/TicketTypes/CapacityConcurrencyTests.cs"

# Then, in parallel:
Task: "TicketTypeModels + ListTicketTypesQuery in src/Acme.Ticketing.Application/TicketTypes/"
Task: "ITicketTypeRepository in src/Acme.Ticketing.Application/TicketTypes/ITicketTypeRepository.cs"
Task: "PagedResult.Extra in src/Acme.Ticketing.Application/Common/PagedResult.cs"
Task: "TicketTypeMapper in src/Acme.Ticketing.Application/TicketTypes/TicketTypeMapper.cs"
```

## Parallel Example: User Story 1

```bash
Task: "CreateVenueTests in tests/Acme.Ticketing.IntegrationTests/Venues/CreateVenueTests.cs"
Task: "ListVenuesTests in tests/Acme.Ticketing.IntegrationTests/Venues/ListVenuesTests.cs"
Task: "UpdateVenueTests in tests/Acme.Ticketing.IntegrationTests/Venues/UpdateVenueTests.cs"
Task: "DeleteVenueTests in tests/Acme.Ticketing.IntegrationTests/Venues/DeleteVenueTests.cs"
Task: "VenuesOpenApiTests in tests/Acme.Ticketing.IntegrationTests/OpenApi/VenuesOpenApiTests.cs"
```

---

## Implementation Strategy

### MVP First (US1)

1. Phase 1 Setup, then Phase 2 Foundational (001 and 002 suites green on the new schema).
2. Phase 3 (US1): venues CRUD. **Validate** with quickstart.md §3.
3. Stop and review: organizers can keep their venue list.

### Incremental Delivery

1. US2 (event location) → US3 (ticket types and capacity) → US4 (roles, isolation, audit), validating each story's Independent Test and quickstart section before the next. After US3 the event is sellable (SC-207).
2. Update `docs/compliance-report.md` as evidence is produced, not only in Polish.
3. Polish: seed data, performance, ADRs, architecture doc, README, the full quickstart run.

### Notes

- [P] = different files, no dependency on an incomplete task.
- Commit in meaningful units using the CLAUDE.md commit format (for example one commit per completed story).
- No Phase 2/3 deferred code (cache decorator, object storage for venue images, real-time availability) belongs in this feature (plan.md Constitution Check "Phase 2 / 3 deferrals").
- Sales rules that depend on sold tickets (quantity floor, delete with sales, per-order limits) belong to feature 004 (spec Assumptions).

---

## Phase 8: Convergence

- [X] T093 Add an integration test in `tests/Acme.Ticketing.IntegrationTests/Events/EventVenueTests.cs` that does a successful `PUT /api/v1/events/{id}` on an event with a venue and two ticket types (one changing the event's title, one changing its venue) and asserts each ticket type's `version` and `updated_at` are unchanged and no `ticket-type.updated` audit record is written, proving the root-only `EventRepository.Update` against a real context per plan: "Why the event version stays put" / research R39 (partial)
- [X] T094 Assert `OccurredAt` within the request window on every `venue.*` and `ticket-type.*` record, and `ActorName` and `CorrelationId` on every `ticket-type.*` record (not only the delete), in `Venue_create_update_and_delete_each_write_one_record` and `Ticket_type_changes_write_ticket_type_records_…` in `tests/Acme.Ticketing.IntegrationTests/Audit/AuditTrailTests.cs` per T080 / SC-204 (partial)
- [X] T095 Cover the three undocumented `DevDataSeeder` fallbacks (a sample venue skipped when the organizer already has a venue with that name in any case; no venue given when the event's tickets offered exceed the venue's capacity; `TryAddTicketType` leaving a changed sample event as it is on `DomainValidationException` / `DomainConflictException`) with tests in `tests/Acme.Ticketing.IntegrationTests/Persistence/DevDataSeederTests.cs`, and describe them in `specs/003-venues-ticket-types/data-model.md` "Seed data" (or remove any that are not wanted) per T085 / FR-226 / research R49 (unrequested)
- [X] T096 Add a domain test in `tests/Acme.Ticketing.UnitTests/Domain/Events/EventTicketTypeTests.cs` for an event with 50 EUR ticket types receiving a 51st in USD, expecting `eventId` "An event can have at most 50 ticket types." (rule #3 before rule #4) per T056 / data-model.md "Aggregate rules" check order (partial)
- [X] T097 Make the US3-12 ended-event integration coverage clock-driven: add a test in `tests/Acme.Ticketing.IntegrationTests/TicketTypes/CreateTicketTypeTests.cs` with its own `ApiFactory` using `FakeTimeProvider` that creates a ticket type on a future event, advances the clock past the event's end, and expects create, update and delete to return 400 `errors.eventId` while get and list still return 200, per T058 / US3/AC12 / FR-219 (partial)
- [X] T098 Add a venue list test in `tests/Acme.Ticketing.IntegrationTests/Venues/ListVenuesTests.cs` with two venues sharing the same `createdAt`, asserting `id`-ascending order between them for both `sort=createdAt` and `sort=-createdAt` per FR-205 / T032 (partial)
- [X] T099 Add the convention indexes `ix_events_venue_id` and `ix_ticket_types_tenant_id` created by migration `AddVenuesAndTicketTypes` to the index tables in `specs/003-venues-ticket-types/data-model.md` ("Changes to Event" and "TicketType") and assert them by name in `tests/Acme.Ticketing.IntegrationTests/Persistence/MigrationTests.cs` per T009 / T025 / data-model.md constraints and indexes (unrequested)
- [X] T100 Update the `TST-05` row of `docs/compliance-report.md` to 8 architecture tests and add the feature 003 evidence "NodaTime only in Infrastructure (`LayerDependencyTests`)", matching the verification table; refresh the test counts after T093–T098 per T090 / `OPS-04` (contradicts)
