---

description: "Task list for feature 006: Check-In"
---

# Tasks: Check-In

**Input**: Design documents from `specs/006-check-in/`

**Prerequisites**: [plan.md](plan.md), [spec.md](spec.md), [research.md](research.md), [data-model.md](data-model.md), [contracts/](contracts/), [quickstart.md](quickstart.md)

**Tests**: Required. The spec (SC-501–SC-509) and the constitution (principle VII: `TST-01`–`TST-05`) require unit, integration and architecture checks for every acceptance scenario, a concurrency test (100 requests × 50 tickets × 20 rounds), a backstop test, tenant-isolation and sensitive-data tests, and Domain + Application line coverage ≥ 80 %. Within each story, write the tests first and confirm they fail before implementing.

**Organization**: Tasks are grouped by user story so each story is its own verifiable increment. Story phases follow spec priority: US1 and US2 (P1), US3 (P2). The `CheckIn` aggregate, the single migration (`AddCheckIns`), the permissions, options, refusal types and test helpers are built once in Foundational. US1 builds the write path with its full refusal order (FR-502 is one method, research R85). US2 proves and wires the request-key and parallel-scan guarantees on that path. US3 adds the three read operations.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependency on an incomplete task)
- **[Story]**: The user story the task belongs to (US1–US3 from spec.md)
- Field constraints are cited as `data-model.md` `Entity.field`; refusals as data-model.md "Check-in refusal"; routes, bodies and statuses as `contracts/check-ins-api.md` and `contracts/attendance-and-lookup-api.md`; roles, policy, rate limit and audit as `contracts/permissions-and-audit.md`; decisions as research R82–R96. The cited document is canonical; tasks state only what they add.

## Path Conventions

> **Layout:** paths such as `src/...`, `tests/...` are relative to `backend/`. Paths starting with `docs/`, `specs/` or `README.md` are relative to the repository root (constitution v1.1.1).

Four Clean Architecture projects `src/Acme.Ticketing.{Domain,Application,Infrastructure,Api}/` and three test projects `tests/Acme.Ticketing.{UnitTests,IntegrationTests,ArchitectureTests}/`, unchanged (plan.md "Project Structure"). `Acme.Ticketing.UnitTests` references only Domain and Application, so tests of Infrastructure classes (the repository, the migration) live in `Acme.Ticketing.IntegrationTests`. No architecture rule changes.

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Confirm that no package is added and that the starting point is green.

- [X] T001 Confirm the baseline before any change: from `backend/` run `dotnet restore --locked-mode`, `dotnet format --verify-no-changes`, `dotnet build -c Release` (0 warnings) and `dotnet test -c Release --filter "Category!=Performance"`; note the test counts (528 unit, 10 architecture, 1028 integration) for the final report. No package or lock file changes in this feature (plan.md "Technical Context", `CB-08`)

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: The `CheckIn` aggregate, ticket code format, permissions and role table, options, cursor page type, the table and its migration, the repository's write side, the five refusal problem types, the any-of policy, the rate limit, log masking and the test helpers that every story uses.

**⚠️ CRITICAL**: No user story work can begin until this phase is complete.

### Tests for the foundation ⚠️ write first, confirm they fail

- [X] T002 [P] Write `CheckInRecordTests` in `tests/Acme.Ticketing.UnitTests/Domain/CheckIns/CheckInRecordTests.cs`: `CheckIn.Record` sets the fields of `data-model.md` `CheckIn.event_id`, `CheckIn.ticket_id`, `CheckIn.ticket_type_name` and `CheckIn.checked_in_at`; trims `CheckIn.gate` and stores a blank one as null; a gate over 100 characters after trimming, an empty id and a blank `CheckIn.staff_id` are refused; `CheckIn.staff_name` is trimmed and cut to its limit; it queues exactly one audit entry `check-in.admitted` with changes `ticketId`, `eventId` and `gate` (omitted when null) and never the code; no public method edits a check-in (FR-505, FR-506, FR-519, research R91)
- [X] T003 [P] Write `TicketCodeFormatTests` in `tests/Acme.Ticketing.UnitTests/Domain/CheckIns/TicketCodeFormatTests.cs`: a generated code (from `ITicketCodeGenerator`) round-trips; surrounding spaces and lower case normalize to the same code; Crockford aliases `O`→`0`, `I`/`L`→`1` apply; 25 and 27 characters, characters outside the alphabet, hyphens, spaces inside, control characters and a 10 000-character string all fail `TryNormalize` without throwing; `Mask` returns the first 4 characters plus `…` and never more, also for short input (research R86, edge cases)
- [X] T004 [P] Update `RolePermissionsTests` in `tests/Acme.Ticketing.UnitTests/Application/Identity/RolePermissionsTests.cs` for the FR-516 table: `check-ins:write` for organizer-admin and door-staff only, `check-ins:read` for organizer-admin, event-manager and door-staff, none for attendee; door staff keep `events:read`, `venues:read`, `ticket-types:read` and gain no order, refund or write permission; every other role's set is unchanged; `check-ins:lookup` is not in `Permissions.All` (research R87)
- [X] T005 [P] Write `CheckInOptionsValidatorTests` in `tests/Acme.Ticketing.UnitTests/Application/CheckIns/CheckInOptionsValidatorTests.cs`: defaults (240 / 240) are valid; both keys fail just below 0 and just above 10080 with a message naming the full key (`CheckIn:OpenBeforeStartMinutes`, `CheckIn:CloseAfterEndMinutes`); `RateLimiting:CheckIn:PermitLimit` and `WindowSeconds` fail below 1 and default to 120 and 60 (`data-model.md` "Options", research R90, `CB-04`)
- [X] T006 [P] Write `CursorPageTests` in `tests/Acme.Ticketing.UnitTests/Application/CheckIns/CursorPageTests.cs`: the cursor codec round-trips `(checked_in_at, id)` as base64url; a malformed, truncated, non-base64 or oversized cursor fails to decode without throwing; `NextCursor` is null and `HasMore` false on the last page; a page with `pageSize + 1` rows reports `HasMore` and trims the extra row (research R88)
- [X] T007 [P] Write `CheckInMigrationTests` in `tests/Acme.Ticketing.IntegrationTests/Persistence/CheckInMigrationTests.cs`: migrate to the latest 005 migration, insert orders, tickets and idempotency rows, apply `AddCheckIns`, assert every existing row keeps every value and no existing table or column changed; assert by name `pk_check_ins`, `ux_check_ins_ticket_id`, `ix_check_ins_tenant_id_event_id_checked_in_at_id` (with its descending columns), the FKs of `CheckIn.tenant_id`, `CheckIn.event_id`, `CheckIn.ticket_id` with `RESTRICT` and of `CheckIn.ticket_type_id` with `SET NULL`, the blank-gate and blank-`CheckIn.staff_id` check constraints and the column lengths of `CheckIn.gate`, `CheckIn.staff_id`, `CheckIn.staff_name` and `CheckIn.ticket_type_name`; assert the trigger `check_ins_append_only` exists (`DAT-03`, `DAT-05`, research R92)

### Implementation for the foundation

- [X] T008 Add the Domain types: `src/Acme.Ticketing.Domain/CheckIns/CheckIn.cs` (aggregate deriving from `Entity`, `ITenantOwned`, `IRecordsAuditEvents`; `Record(...)` as in data-model.md "CheckIn.Record"; fields `CheckIn.event_id`, `CheckIn.ticket_id`, `CheckIn.ticket_type_id`, `CheckIn.ticket_type_name`, `CheckIn.checked_in_at`, `CheckIn.gate`, `CheckIn.staff_id`, `CheckIn.staff_name`; no update path), `src/Acme.Ticketing.Domain/CheckIns/TicketCodeFormat.cs` (`TryNormalize`, `Normalize`, `Mask`, sharing the alphabet constant of `ITicketCodeGenerator`) and `src/Acme.Ticketing.Domain/CheckIns/CheckInRefusal.cs` (the five reasons of data-model.md "Check-in refusal" as an enum plus the exception types that carry their members). Make T002 and T003 pass. Domain references no framework or database package (`A01`, `A03`)
- [X] T009 [P] Add `check-ins:write`, `check-ins:read` and the `CheckInsLookup` policy name to `src/Acme.Ticketing.Application/Identity/Permissions.cs` (policy name only, not in `Permissions.All`) and map them in `src/Acme.Ticketing.Application/Identity/RolePermissions.cs` per `contracts/permissions-and-audit.md` "Role table". Make T004 pass
- [X] T010 [P] Add `src/Acme.Ticketing.Application/CheckIns/CheckInOptions.cs` (`OpenBeforeStartMinutes`, `CloseAfterEndMinutes`, as in data-model.md "Options") with its validator, register it in `src/Acme.Ticketing.Application/DependencyInjection.cs` as validated-at-startup options, and add the `CheckIn` entry (`PermitLimit`, `WindowSeconds`) to `src/Acme.Ticketing.Api/Security/RateLimitingOptions.cs` with its validation. Add the defaults to `src/Acme.Ticketing.Api/appsettings.json`. Make T005 pass
- [X] T011 [P] Add `src/Acme.Ticketing.Application/Common/CursorPage.cs`: `CursorPage<T>` (`Items`, `PageSize`, `NextCursor`, `HasMore`), the `ICursorPagedResult` marker the envelope filter reads, and the opaque codec. Make T006 pass
- [X] T012 Add the Application write-side abstractions: `src/Acme.Ticketing.Application/CheckIns/ICheckInRepository.cs` (extends `IRepository<CheckIn>`; `LockTicketAsync`, `FindForTicketAsync`, `FindTicketByCodeAsync` returning the ticket with its ticket type id and name and its event id), `ICheckInService` with `AdmitAsync(eventId, ticketCode, gate, ct)`, and `CheckInModels.cs` with the admitted result record (the fields of `contracts/check-ins-api.md` "201 Created"; no buyer, no order, no full code, no `TenantId`, `API-08`). Read-side members are added in US3
- [X] T013 Add the Infrastructure mapping: `src/Acme.Ticketing.Infrastructure/Persistence/Configurations/CheckInConfiguration.cs` (table, keys, lengths and constraints of `data-model.md` `CheckIn.id`, `CheckIn.tenant_id`, `CheckIn.event_id`, `CheckIn.ticket_id`, `CheckIn.ticket_type_id`, `CheckIn.ticket_type_name`, `CheckIn.checked_in_at`, `CheckIn.gate`, `CheckIn.staff_id` and `CheckIn.staff_name`, tenant filter, `Restrict` / `SET NULL` deletes), the `DbSet<CheckIn>` in `src/Acme.Ticketing.Infrastructure/Persistence/TicketingDbContext.cs`, then create the migration with `dotnet ef migrations add AddCheckIns --project src/Acme.Ticketing.Infrastructure --startup-project src/Acme.Ticketing.Api --output-dir Persistence/Migrations`. Edit the generated migration to add the `check_ins_append_only` trigger function and trigger (UPDATE and DELETE raise) and its `Down`, as the audit table's triggers do. Run `dotnet ef migrations has-pending-model-changes` (must report none) and discard any lock file change. Make T007 pass
- [X] T014 Implement `src/Acme.Ticketing.Infrastructure/Persistence/Repositories/CheckInRepository.cs`: `FindTicketByCodeAsync` through the tenant filter and the unique code index, joined to its order line for the ticket type; `LockTicketAsync` as the raw `SELECT … FROM tickets WHERE id = @id AND tenant_id = @tenant FOR UPDATE` naming the tenant from `ITenantContext` explicitly and returning existence only (Complexity Tracking in plan.md); `FindForTicketAsync` by `ticket_id`. Register it in `src/Acme.Ticketing.Infrastructure/DependencyInjection.cs` and the Application services in `AddApplication()` (`CB-03`)
- [X] T015 [P] Add the five refusals to the API: `src/Acme.Ticketing.Api/Infrastructure/ProblemTypes.cs` and `GlobalExceptionHandler.cs` map the Domain refusal exceptions to 404 `ticket-code-not-recognized` and 422 `check-in-not-open`, `ticket-for-different-event`, `ticket-already-checked-in`, `ticket-void`, each with the extension members of `contracts/check-ins-api.md` "Refusals" (`opensAt`, `closesAt` or `eventDeleted`; `ticketEventId`, `ticketEventTitle`; `checkedInAt`, `gate`, `staffName`) and `traceId` / `correlationId`. Never 409 for a refusal (research R84). Add `pageSize`, `nextCursor` and `hasMore` as nullable members of `EnvelopeMeta` in `src/Acme.Ticketing.Api/Infrastructure/Envelope.cs` and the matching branch for `ICursorPagedResult` in `EnvelopeResultFilter.cs` (`nextCursor` omitted on the last page)
- [X] T016 [P] Register the any-of policy `check-ins:lookup` (an assertion over the two permission claims, built with the active-organizer requirement) in `src/Acme.Ticketing.Api/Security/AuthorizationSetup.cs`; add the `check-in` rate limit policy (120 / 60 s, partition `user:<sub>`, 429 with `Retry-After`) to `src/Acme.Ticketing.Api/Security/RateLimitingSetup.cs`; add `ticketCode` to the masked fields in `src/Acme.Ticketing.Api/Observability/SensitiveDataMasking.cs` and `Options/LoggingMaskOptions.cs`; add the `checkins` counter (tag `result` only) to the existing meter (`SEC-01`, `SEC-02`, `SEC-05`, `API-11`, `OBS-05`)
- [X] T017 Extend the integration test helpers in `tests/Acme.Ticketing.IntegrationTests/Infrastructure/ApiFactory.cs` and `TestTokens.cs` (door-staff, event-manager, attendee and a second organizer's tokens) and add `tests/Acme.Ticketing.IntegrationTests/Infrastructure/CheckInTestHelpers.cs`: create an organizer with an event and ticket types, buy and pay an order to obtain valid tickets with their codes, refund an order, send a check-in request with a key, and move the `FakeTimeProvider` relative to the event's period

**Checkpoint**: The table, aggregate and policies exist; no endpoint yet. T002–T007 pass.

---

## Phase 3: User Story 1 - Door staff check in a valid ticket (Priority: P1) 🎯 MVP

**Goal**: Door staff send a scanned code and the event; a valid ticket is admitted and recorded once, with its audit record, and every refusal is plain and records nothing.

**Independent Test**: Issue a ticket through a paid order, check it in as door staff, then check that the ticket shows as checked in and exactly one check-in exists with the right event, ticket, staff member and time (quickstart sections 1 and 2).

### Tests for User Story 1 ⚠️ write first, confirm they fail

- [X] T018 [P] [US1] Write `CheckInServiceTests` in `tests/Acme.Ticketing.UnitTests/Application/CheckIns/CheckInServiceTests.cs` with NSubstitute stores and a `FakeTimeProvider`: admit records one check-in with the staff id and name from `ICurrentUser` and the provider's time; the refusal order of FR-502 for every pair of applicable reasons (code not recognized, event not found / not open, different event, already checked in, void) and for all five at once; a malformed code is refused before any repository call; the period edges are inclusive (`StartsAt − OpenBeforeStart` and `EndsAt + CloseAfterEnd` admit, one tick outside refuses) and use the options; a soft-deleted event gives `eventDeleted`; a checked-in ticket that is also void gives "already checked in"; a refusal logs `CheckInRefused` with the masked prefix and never the full code (R85, R86, R91)
- [X] T019 [P] [US1] Write `CheckInTests` in `tests/Acme.Ticketing.IntegrationTests/CheckIns/CheckInTests.cs` for US1 scenarios 1–6: 201 with the body of `contracts/check-ins-api.md` and `Location` pointing at the event's check-in list; void ticket → 422 `ticket-void`; malformed, unknown and another organizer's code → byte-identical 404 `ticket-code-not-recognized`; a ticket of event B at event A → 422 `ticket-for-different-event` naming B; deleted event, and now before `opensAt` or after `closesAt` → 422 `check-in-not-open` with the right members; event manager and attendee → 403, no token → 401; unknown and another organizer's event → 404 `not-found`; no check-in row exists after any refusal; the gate is trimmed, blank means none, 101 characters → 400; unknown body fields (`tenantId`, `staffId`) are ignored (FR-501–FR-505, FR-515, FR-517)
- [X] T020 [P] [US1] Write `CheckInPeriodTests` in `tests/Acme.Ticketing.IntegrationTests/CheckIns/CheckInPeriodTests.cs` with `FakeTimeProvider` and changed `CheckIn` settings (a second `ApiFactory`): both edges inclusive, one second outside refused, a zero-minute setting, and the client's clock ignored (FR-503)
- [X] T021 [P] [US1] Write `tests/Acme.Ticketing.IntegrationTests/Audit/CheckInAuditTests.cs` (a new class beside `AuditTrailTests`) for SC-506: every successful check-in has exactly one audit record (item type `check-in`, action `check-in.admitted`, item id the check-in id, the staff member as actor, changes `ticketId`, `eventId`, `gate`, no code and no buyer data) and every refusal of T019 writes none; a failure after the insert but before commit leaves neither row (FR-504, FR-519)
- [X] T022 [P] [US1] Extend `tests/Acme.Ticketing.IntegrationTests/Security/AuthorizationMatrixTests.cs` and `RolePermissionTests.cs` with the `POST …/check-ins` row of `contracts/permissions-and-audit.md` "Permission per new operation" (organizer-admin and door-staff pass, event-manager and attendee 403, no credential 401, another organizer's event 404, deactivated organizer 403) and "door staff gain only the two new permissions" (FR-516, FR-517, SC-505)

### Implementation for User Story 1

- [X] T023 [US1] Implement `src/Acme.Ticketing.Application/CheckIns/CheckInService.cs` `AdmitAsync` as the single ordered method of plan.md "Write path": normalize (`TicketCodeFormat`); find the ticket through the tenant filter; find the event with only the soft-delete filter off; period check with `TimeProvider` and `CheckInOptions`; different event; then inside `ExecuteInTransactionAsync` with the request token take the ticket lock, find the check-in (→ already checked in with its time, gate and staff name), check void, `CheckIn.Record`, add and save (the interceptor writes the audit record in the same save), and return the admitted result. Increment the `checkins` counter with `result` and log `CheckInRefused` (reason, event id, masked prefix) on every refusal. Add `CheckInMapper.cs` (Mapperly) and register `ICheckInService`. Make T018 pass
- [X] T024 [US1] Add `src/Acme.Ticketing.Api/Controllers/V1/CheckInsController.cs` with `POST /api/v1/events/{eventId}/check-ins` (`[Authorize(Policy = check-ins:write)]`, `[EnableRateLimiting("check-in")]`, 201 with `Location` to the list, kebab-case route), `src/Acme.Ticketing.Api/Contracts/CheckIns/CheckInRequest.cs` and its FluentValidation validator (blank `ticketCode` → 400, gate over 100 → 400; the rules repeat in Domain, `API-04`) and `src/Acme.Ticketing.Api/Mapping/CheckInsApiMapper.cs`. The tenant and staff come only from the token. Make T019, T020, T021 and T022 pass
- [X] T025 [US1] Fix whatever T018–T022 reveal in `CheckInService.cs`, `CheckInRepository.cs`, `GlobalExceptionHandler.cs` and the controller until they pass; run quickstart sections 1 and 2 against the running API and confirm that no refusal leaves a row or an audit record

**Checkpoint**: Door staff can check a ticket in and get every refusal. Stop and validate: US1 alone is a usable MVP for a quiet door.

---

## Phase 4: User Story 2 - A repeated scan never admits twice (Priority: P1)

**Goal**: A resent request replays its first answer (success or refusal), a new scan of a used ticket is refused with the first check-in's details, and parallel scans of one ticket admit exactly once.

**Independent Test**: Check in the same ticket twice with the same key, twice with different keys and from two scanners at once; exactly one check-in exists and each answer is the right one (quickstart sections 3 and 4).

### Tests for User Story 2 ⚠️ write first, confirm they fail

- [X] T026 [P] [US2] Write `CheckInIdempotencyTests` in `tests/Acme.Ticketing.IntegrationTests/CheckIns/CheckInIdempotencyTests.cs` for US2 scenarios 1–8: the same key and body replays status, body and `checkedInAt` with `Idempotency-Replayed: true` and records nothing; a new key on a used ticket → 422 `ticket-already-checked-in` with time, gate and staff name and the first check-in unchanged; the same key with another body or path → 422 `idempotency-key-reused`; two identical in-flight requests → one 201 and one 409 `idempotency-key-in-use`, one row; two scanners with different keys → one 201 and one 422; no key → 400 on field `Idempotency-Key`; a refusal replays as the same refusal after circumstances changed (event deleted, period passed, ticket refunded); the same key by two staff members of one organizer is processed twice; a limited (429) request does not consume its key (FR-507–FR-511, SC-502)
- [X] T027 [P] [US2] Write `CheckInConcurrencyTests` in `tests/Acme.Ticketing.IntegrationTests/CheckIns/CheckInConcurrencyTests.cs`: SC-501 with 100 simultaneous requests (different keys) for each of 50 tickets, repeated 20 times (fresh tickets per round) — exactly one check-in per ticket, exactly one 201 per ticket, every other 422 `ticket-already-checked-in`; the attendance poll of SC-508 is not part of this task: it is its own test, `AttendanceUnderLoadTests`, added in T040 once the read path exists; a slow request for one ticket does not delay others (edge case)
- [X] T028 [P] [US2] Write `CheckInBackstopTests` in `tests/Acme.Ticketing.IntegrationTests/CheckIns/CheckInBackstopTests.cs`: a raw SQL insert of a second check-in for one ticket fails on `ux_check_ins_ticket_id`; a unique violation that reaches the handler maps to 409 and not 500 (`DAT-05`); raw `UPDATE` and `DELETE` of a check-in are refused by the trigger; a refund after a check-in leaves the check-in and a check-in after a refund sees `void`, with no deadlock when both run in parallel 50 times (FR-506, FR-520, research R83, R92)
- [X] T029 [P] [US2] Write `CheckInCancellationTests` in `tests/Acme.Ticketing.IntegrationTests/CheckIns/CheckInCancellationTests.cs`: a request cancelled (client disconnect or host stopping) before commit leaves neither a check-in nor an audit record and releases its key; after a committed check-in whose answer was lost, a repeat with the same key replays the stored answer and a repeat with a new key answers "already checked in" with the first check-in's details (edge case "shutting down", research R96)

### Implementation for User Story 2

- [X] T030 [US2] Put the check-in action behind the existing `Idempotency-Key` middleware exactly as feature 004's purchase is (same attribute or endpoint metadata; no change to the middleware or its store): the key is required, scoped to `(tenant, caller)`, 2xx and 4xx answers other than 409 are stored, so the 404 and 422 refusals replay. Add the header validation message, document the `Idempotency-Key` header and the refusal responses in the OpenAPI output (`src/Acme.Ticketing.Api/OpenApi/…`), and confirm that `ICheckInService.AdmitAsync` is the only place a future `ICheckInNotifier` would be called (plan.md "Phase 2 / 3 deferrals"). Make T026 pass
- [X] T031 [US2] Fix whatever T026–T029 reveal in `CheckInService.cs` and `CheckInRepository.cs` (lock scope, the unique-violation mapping, cancellation handling) until they pass; run quickstart sections 3 and 4 and record any difference from the quickstart text

**Checkpoint**: One ticket, one entry, also under parallel load and resent requests. US1 + US2 are the minimum release.

---

## Phase 5: User Story 3 - Organizers follow attendance and review check-ins (Priority: P2)

**Goal**: Organizer users read the attendance summary and page through an event's check-ins; door staff and organizer users look a ticket up without changing anything; another organizer's data is unreachable.

**Independent Test**: Check in several tickets, read the summary and page through the history with filters, look up one checked-in and one unused ticket, and confirm that another organizer's data answers "not found" (quickstart sections 5 and 6).

### Tests for User Story 3 ⚠️ write first, confirm they fail

- [X] T032 [P] [US3] Write `CheckInQueryServiceTests` in `tests/Acme.Ticketing.UnitTests/Application/CheckIns/CheckInQueryServiceTests.cs`: list maps rows to the response (code prefix only, no buyer), the page size defaults to 20 and is capped at 100, `from` after `to` and a malformed cursor are validation errors, an unknown event is not found; attendance totals are the sum of the groups and `issued = checkedIn + notYet`; lookup returns `valid`, `void` or `checkedIn` with the `checkIn` details only for `checkedIn`, and `checkedIn` wins over `void` (data-model.md "Ticket derived state")
- [X] T033 [P] [US3] Write `ListCheckInsTests` in `tests/Acme.Ticketing.IntegrationTests/CheckIns/ListCheckInsTests.cs` for US3 scenarios 2, 3 and 6: newest first with ties broken by id; default 20 and maximum 100; `meta` has `pageSize`, `nextCursor` and `hasMore` (`nextCursor` absent on the last page, empty event gives `data: []`); filters by gate (case-insensitive), `staffId` and a time range (both bounds inclusive); an unknown query parameter or a `sort` → 400; a malformed cursor → 400 on `cursor`; cursor stability: check-ins added between two pages are neither skipped nor repeated (`API-09`, research R88)
- [X] T034 [P] [US3] Write `AttendanceTests` in `tests/Acme.Ticketing.IntegrationTests/CheckIns/AttendanceTests.cs` for US3 scenarios 1 and 6 and SC-508: 120 valid tickets with 45 checked in give 120 / 45 / 75 in total and per ticket type; a void ticket never checked in is not issued; a ticket checked in and refunded afterwards stays issued and checked in; ticket types without tickets show zeros; a deleted type keeps its name with `ticketTypeId: null`; no check-ins shows 0; any query parameter → 400
- [X] T035 [P] [US3] Write `TicketLookupTests` in `tests/Acme.Ticketing.IntegrationTests/CheckIns/TicketLookupTests.cs` for US3 scenario 4: `valid`, `void` and `checkedIn` (with `checkIn` details) for the three states, also a refunded-after-check-in ticket; a ticket of another event of the organizer returns its own event id and title; the response never has buyer, order or full code; no `Idempotency-Key` is needed; repeating a lookup changes no row; blank code → 400; malformed, unknown and foreign codes → identical 404 `ticket-code-not-recognized` (FR-512, FR-523)
- [X] T036 [P] [US3] Write `CheckInTenantIsolationTests` in `tests/Acme.Ticketing.IntegrationTests/CheckIns/CheckInTenantIsolationTests.cs` for SC-504 and US3 scenario 5 with two organizers each having events and check-ins: organizer A's check-in, list, attendance and lookup on B's events and tickets return the same bytes as for unknown ids; A's attempt to check in B's ticket takes no lock and records nothing; a list never contains B's rows; counts of A never include B's tickets (FR-515, FR-521, research R83)
- [X] T037 [P] [US3] Extend `tests/Acme.Ticketing.IntegrationTests/Security/AuthorizationMatrixTests.cs` with the three read routes of `contracts/permissions-and-audit.md`: list and attendance → organizer-admin, event-manager, door-staff 200, attendee 403; lookup → the same with the any-of policy; every route 401 without credential and 404 for another organizer's event (SC-505)

### Implementation for User Story 3

- [X] T038 [US3] Extend `src/Acme.Ticketing.Application/CheckIns/ICheckInRepository.cs` and implement in `src/Acme.Ticketing.Infrastructure/Persistence/Repositories/CheckInRepository.cs`: `SearchAsync` (keyset predicate `(checked_in_at, id) < (@time, @id)`, `pageSize + 1` rows, filters by gate, staff id and time range, using `ix_check_ins_tenant_id_event_id_checked_in_at_id`), `GetAttendanceAsync` (one grouped statement over the event's tickets joined to `order_lines` and left-joined to `check_ins`, with the definitions of data-model.md "Attendance summary", research R89; the seam for a cached decorator in Phase 2) and `LookupAsync`. All go through the tenant filter
- [X] T039 [US3] Add `src/Acme.Ticketing.Application/CheckIns/CheckInQueryService.cs` (`ICheckInQueryService`: list, attendance, lookup), `ListCheckInsQuery.cs`, the response records of `contracts/attendance-and-lookup-api.md` and `contracts/check-ins-api.md` "list" in `CheckInModels.cs` (code prefix from `TicketCodeFormat.Mask`, never buyer data) and the mappers in `CheckInMapper.cs`; register in `AddApplication()`. Make T032 pass
- [X] T040 [US3] Add `GET /api/v1/events/{eventId}/check-ins` to `CheckInsController.cs`, `src/Acme.Ticketing.Api/Controllers/V1/AttendanceController.cs` (`GET …/attendance`, `check-ins:read`) and `src/Acme.Ticketing.Api/Controllers/V1/TicketLookupsController.cs` (`POST …/ticket-lookups`, policy `check-ins:lookup`, 200, no key); add `ListCheckInsRequest`, `TicketLookupRequest` and their validators in `src/Acme.Ticketing.Api/Contracts/CheckIns/`, the query-parameter allow-list for the list (`cursor`, `pageSize`, `gate`, `staffId`, `from`, `to`) and an empty one for attendance, and the mappings in `CheckInsApiMapper.cs`. Make T033, T034, T035, T036 and T037 pass, and add `AttendanceUnderLoadTests` in `tests/Acme.Ticketing.IntegrationTests/CheckIns/AttendanceUnderLoadTests.cs`: during parallel check-ins (as in T027) poll the attendance numbers and assert `issued = checkedIn + notYet` and `checkedIn` equals the check-in rows seen in the same snapshot (SC-508)
- [X] T041 [US3] Fix whatever T032–T037 reveal until they pass; run quickstart sections 5 and 6

**Checkpoint**: All three stories work. Organizers see attendance and history; door staff can look a ticket up.

---

## Phase 6: Polish & Cross-Cutting Concerns

**Purpose**: Sample data, remaining proofs, performance, documentation, compliance report and the full gates.

- [X] T042 [P] Add the check-in sample data to `src/Acme.Ticketing.Infrastructure/Persistence/Seeding/DevDataSeeder.cs` (up to two valid tickets without a check-in per sample event with paid tickets, by the sample door staff user, gates "North door" and "South door", at `now`, built through `CheckIn.Record`, Development and Testing only, a no-op the second time) and extend `tests/Acme.Ticketing.IntegrationTests/Persistence/DevDataSeederTests.cs` for FR-522: loading twice adds no row and Production loads nothing (`DAT-06`, research R93)
- [X] T043 [P] Write `tests/Acme.Ticketing.IntegrationTests/CheckIns/CheckInSensitiveDataTests.cs` (no `SensitiveDataScanTests` class exists; the masking tests live in `LoggingTests`) for SC-507: after the full check-in flows of this feature, the captured logs and every response body contain no full ticket code (only the 4-character prefix), no buyer name and no buyer email, including for refusals, replays and a deliberately logged body (`ticketCode` masked) (FR-523)
- [X] T044 [P] Write `tests/Acme.Ticketing.IntegrationTests/CheckIns/CheckInRateLimitTests.cs` (its own host with a low check-in limit, beside `RateLimitingTests`) for FR-518: with a low `RateLimiting:CheckIn:PermitLimit` the next check-in gets 429 with `Retry-After` and ProblemDetails, records nothing and does not consume its key; lookups and the list use only the global limit; each staff member has their own partition
- [X] T045 [P] Write `CheckInOpenApiTests` in `tests/Acme.Ticketing.IntegrationTests/OpenApi/CheckInOpenApiTests.cs`: the generated document lists the 4 operations with their permissions, the required `Idempotency-Key` header on the check-in, the 201/400/401/403/404/422/429 responses with the refusal `type`s, and the cursor parameters of the list (`API-03`, SC-509)
- [X] T046 [P] Write `CheckInPerformanceTests` in `tests/Acme.Ticketing.IntegrationTests/Performance/CheckInPerformanceTests.cs` (`Category=Performance`, local only): 5,000 tickets issued for one event, 20 scanners at once, p95 under 1 second for a mix of admits and refusals (SC-503, research R94)
- [X] T047 [P] Write the ADRs `docs/adr/0022-check-in-as-append-only-record.md` (research R82, R83, R92: derived ticket state, ticket lock plus unique index, append-only trigger) and `docs/adr/0023-cursor-paging-and-refusal-statuses.md` (R84, R88: first cursor paging, refusals as 404/422 so the key replays them, lookup as POST), each with context, decision, alternatives and consequences, and add them to the ADR index if one exists (`DEL-05`)
- [X] T048 [P] Update `README.md` (the 2 permissions and role table, the 4 routes, the `CheckIn` and `RateLimiting:CheckIn` settings with defaults, the five refusal types, test commands for `FullyQualifiedName~CheckIns`), `docs/architecture.md` (CheckIns module, the lock order event → ticket with no order lock, the check-in sequence, the `ICheckInNotifier` and cached-summary seams for Phase 2) and `backend/src/Acme.Ticketing.Api/Acme.Ticketing.Api.http` (check-in, list, attendance and lookup requests)
- [X] T049 Update `docs/compliance-report.md`: add evidence rows with implementing files and covering tests for `API-10`, `SEC-06`, `SEC-07`, `SEC-02`, `SEC-05`, `API-01`, `API-02`, `API-03`, `API-04`, `API-05`, `API-08`, `SEC-01`, `API-06`, `API-07`, `API-09`, `API-11`, `API-14`, `API-15`, `DAT-01`, `DAT-04`, `DAT-05`, `DAT-06`, `TST-03`, `TST-04`, `TST-05`, `CB-04`, `DEL-05` and `OPS-04`; no item changes status; keep the entries for deferred items unchanged; record the final test counts and coverage (`OPS-04`)
- [X] T050 Run the full gates from `backend/`: `dotnet restore --locked-mode` (no lock file diff), `dotnet format --verify-no-changes`, `dotnet build -c Release` (0 warnings), `dotnet test -c Release --filter "Category!=Performance" --collect:"XPlat Code Coverage" --results-directory TestResults`, `dotnet ef migrations has-pending-model-changes`, then the `reportgenerator` gate (Domain + Application ≥ 80 % lines); run `CheckInPerformanceTests` once locally; fix any failure and record the counts in the compliance report
- [X] T051 Walk through [quickstart.md](quickstart.md) sections 1–7 by hand, record the result of each section in `docs/compliance-report.md`, and tick this task only when every expected result is seen

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: none.
- **Foundational (Phase 2)**: depends on Setup; blocks every story. Inside it: tests T002–T007 before their implementation; T008 before T009–T014; T012 before T014; T013 before T014 and T007 passing; T015 after T008, T009 and T011 (it uses `ICursorPagedResult`); T016 after T008, T009 and T010 (it uses the `RateLimiting:CheckIn` options); T017 after T013 and T016 (needs the tokens and policies).
- **User Story 1 (Phase 3)**: depends on Foundational. It builds the whole write path including its lock and all five refusals.
- **User Story 2 (Phase 4)**: depends on US1 (it proves and wires behaviour on the same action). The SC-508 attendance poll lives in `AttendanceUnderLoadTests` (T040, US3), so US2 has no dependency on US3.
- **User Story 3 (Phase 5)**: depends on Foundational and on US1 for data to read. It is independent of US2.
- **Polish (Phase 6)**: depends on all stories. T050 and T051 come last.

### Within each story

- Tests first and failing, then implementation.
- Domain before Application before Infrastructure before Api; repository before service; service before controller.

### Parallel Opportunities

- Foundational tests T002–T007 touch different files and can be written together; implementation tasks T009, T010, T011, T015 and T016 are [P].
- US1 tests T018–T022 are all [P]; US2 tests T026–T029 are all [P]; US3 tests T032–T037 are all [P].
- US2 and US3 can be built by different people once US1 is done.
- Polish tasks T042–T048 are [P].

---

## Parallel Example: Foundational tests

```bash
Task: "CheckInRecordTests in tests/Acme.Ticketing.UnitTests/Domain/CheckIns/CheckInRecordTests.cs"
Task: "TicketCodeFormatTests in tests/Acme.Ticketing.UnitTests/Domain/CheckIns/TicketCodeFormatTests.cs"
Task: "CheckInOptionsValidatorTests in tests/Acme.Ticketing.UnitTests/Application/CheckIns/CheckInOptionsValidatorTests.cs"
Task: "CheckInMigrationTests in tests/Acme.Ticketing.IntegrationTests/Persistence/CheckInMigrationTests.cs"
```

## Parallel Example: User Story 3

```bash
# Tests together:
Task: "ListCheckInsTests in tests/Acme.Ticketing.IntegrationTests/CheckIns/ListCheckInsTests.cs"
Task: "AttendanceTests in tests/Acme.Ticketing.IntegrationTests/CheckIns/AttendanceTests.cs"
Task: "TicketLookupTests in tests/Acme.Ticketing.IntegrationTests/CheckIns/TicketLookupTests.cs"
Task: "CheckInTenantIsolationTests in tests/Acme.Ticketing.IntegrationTests/CheckIns/CheckInTenantIsolationTests.cs"
```

---

## Implementation Strategy

### MVP first (User Story 1, with User Story 2)

1. Phase 1, then Phase 2 (the migration and aggregate first, with the existing suite green).
2. Phase 3 (US1): door staff can admit and refuse. Stop and validate with quickstart sections 1–2.
3. Phase 4 (US2): resent and parallel scans never admit twice. US1 and US2 are both P1 and together are the minimum release.

### Incremental delivery

1. Foundation → table, aggregate, policies, no endpoint.
2. US1 → check in. US2 → request keys and the concurrency proof.
3. US3 → attendance, history and lookup.
4. Polish → sample data, scans, performance, docs, compliance report, full gates, quickstart.

### Commit guidance (CLAUDE.md "Commit messages")

Commit by size, not by step: one commit for `tasks.md` itself; then the implementation in meaningful units (for example Foundational with US1; US2 with US3; Polish), each with its code, tests, docs and `[X]` ticks.

---

## Notes

- [P] tasks = different files, no dependency on an incomplete task.
- [Story] labels map tasks to user stories; Setup, Foundational and Polish tasks have none.
- A refusal is never a 409 (research R84): the key middleware must be able to replay it.
- No operation edits or deletes a check-in; "checked in" is derived and never written to `tickets` or `orders` (research R82).
- The ticket code is a secret: body only, normalized in one place, masked to 4 characters in logs, never in a URL.
- Avoid: `Task.Delay` in tests (use `FakeTimeProvider` and real waits on the database), cross-story dependencies other than the ones listed above, and metric tags that hold tenant, ticket, buyer or code data.
