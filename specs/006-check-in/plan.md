# Implementation Plan: Check-In

**Branch**: `006-check-in` | **Date**: 2026-12-05 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `specs/006-check-in/spec.md`

## Summary

Door staff (existing role `door-staff`, same identity provider, tenant from the token) check an
attendee in with one request, `POST /api/v1/events/{eventId}/check-ins`, carrying the scanned ticket
code and an optional gate. Organizer users read an event's attendance summary and page through its
check-ins, and door staff or organizer users look a ticket up without changing anything. `CheckIn` is
a new append-only aggregate with a unique `ticket_id`. A ticket's "checked in" state is derived from
it, not stored on the ticket, so check-in never writes to a feature 004 row (research R82).

"One ticket, one entry" is enforced twice. The write path takes the ticket row `FOR UPDATE`, looks
for a check-in and inserts one, so a parallel scan of the same ticket waits and then gets "already
checked in". The unique index on `ticket_id` is the backstop if the application check is bypassed
(R83). Different tickets never wait for each other, and the lock order has no cycle with refunds
(R83).

The request key reuses feature 004's `Idempotency-Key` middleware and store unchanged. That middleware
stores 2xx and 4xx answers except 409, so refusals are 404 and 422 with distinct problem `type`s and
never 409: only then can a repeated key replay "already checked in" as FR-508 requires (R84). The
refusal order of FR-502 is one method in Application (R85). The ticket code is a secret: it is
normalized in one place (R86), travels in a body and never in a URL (R87), and is masked in logs.

History is paged by position with an opaque cursor (the first cursor paging in the API, R88). The
attendance summary is one grouped statement, so its numbers agree with each other (R89). A successful
check-in writes its audit record through the existing `IRecordsAuditEvents` path in the same save
(R91), and refused scans are logged only. Decisions and alternatives: [research.md](research.md)
(R82–R96).

## Technical Context

**Language/Version**: C# 14 / .NET 10 (LTS), SDK pinned in `global.json` (unchanged)

**Primary Dependencies**: as in 005. No new packages, so the lock files don't change.

**Storage**: PostgreSQL 18 via EF Core 10. One additive migration `AddCheckIns` with the new table
`check_ins` (unique `ticket_id`, FKs, check constraints, a list index and an append-only trigger,
data-model.md). Existing tables don't change. The ticket row lock is raw SQL in Infrastructure.

**Testing**: xUnit v3, NSubstitute, Shouldly, Testcontainers.PostgreSql, Respawn, ArchUnitNET,
`FakeTimeProvider` (unchanged). The new tests are listed in research R95. The concurrency tests are
`CheckInConcurrencyTests` (SC-501: 100 × 50, repeated 20 times) and `CheckInIdempotencyTests`.
`SensitiveDataScanTests` gains SC-507, `CheckInPerformanceTests` covers SC-503, and the authorization
matrix covers the 4 new operations.

**Target Platform**: Linux container (chiseled, non-root), unchanged. No outbound calls.

**Project Type**: Web service (REST API), single backend solution

**Performance Goals**: SC-503: p95 < 1 s for a check-in with 5,000 tickets issued for the event and 20
scanners at once, on a developer machine (`Category=Performance`). A check-in is at most four short
statements in one transaction. The lock is per ticket, so scanners don't block each other.

**Constraints**: 0 build warnings. The tenant and staff identity come only from the token. No
operation edits or deletes a check-in. Ticket codes appear in logs only as a 4-character prefix, and
buyer name and email appear in no response of this feature. A refusal records nothing and writes no
audit record. Existing responses and tables don't change, and the migration is additive.

**Scale/Scope**: 4 new endpoints (1 write, 3 reads), 1 new entity, 2 new permissions, 1 new policy
that accepts either of them, 1 named rate limit policy, 1 new option section, 1 migration and 2 ADRs.
No checklist item changes status (all exercised items are already Pass); the compliance report gains
evidence rows.

No `NEEDS CLARIFICATION` remains. All open choices are resolved in [research.md](research.md).

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Principle | How this plan complies | Status |
|---|---|---|
| **I. Clean Architecture & One Composition Root** | `CheckIn`, `TicketCodeFormat` (normalization), `CheckInRefusal` types and the audit entries are plain C# in Domain. `ICheckInService`, `ICheckInQueryService`, their models, Mapperly mappers, `ICheckInRepository`, `CheckInOptions` and `CursorPage` are in Application. The EF configuration, the repository with the lock SQL, the migration and the seed data are in Infrastructure. The controller, request DTOs, validators and the `check-in` rate limit policy are in Api. Registrations go only through `AddApplication()` / `AddInfrastructure()` / `AddApi()`, so `Program.cs` is unchanged (`CB-03`). A check-in becomes an entity only through `CheckIn.Record` (`A03`). Responses are dedicated records with no `TenantId`, no entity and no buyer data (`API-08`). No architecture rule changes (`TST-05`). | ✅ |
| **II. Tenant Isolation (NON-NEGOTIABLE)** | `CheckIn` is `ITenantOwned`, so the named `Tenant` filter and tenant stamping apply. Ticket, event and check-in lookups go through the filters. A ticket or event of another organizer is "code not recognized" or 404, the same answer as an unknown one (FR-515). The ticket `FOR UPDATE` statement names `tenant_id = @tenant` explicitly (Complexity Tracking). The ticket code's global unique index is a uniqueness constraint only: lookups by code still go through the tenant filter, as in 004. Idempotency keys stay scoped to `(tenant, caller)`. `TST-04`: the auto-enumerating matrix covers 401/403/404 for the 4 operations, and `CheckInTenantIsolationTests` covers SC-504 with two organizers. | ✅ |
| **III. Secure by Default** | Every new action has `[Authorize(Policy = …)]` with `check-ins:write`, `check-ins:read` or the any-of lookup policy, all generated with the active-organizer requirement (`SEC-01`, `SEC-02`). The role table changes only in `RolePermissions`. `ticketCode` joins the masked fields and bodies are still not logged (`SEC-05`, R86). The scanned code never appears in a URL or query string (R87). The `check-in` limit is added on top of the global limit, with 429 + `Retry-After` (`API-11`). CORS and `no-store` are unchanged (`API-12`, `API-13`). No new secret and no new package (`SEC-04`, `SEC-08`). | ✅ |
| **IV. Audit Trail & Data Integrity** | A check-in writes `check-in.admitted` in the same save through the existing interceptor, with the staff member as actor (`SEC-07`, R91). `CheckIn` derives from `Entity`: UUID v7, stamps, version (`D04`, `D06`, `D07`) and is never updated or deleted (a trigger refuses it, R92). PK, FKs, the unique `ticket_id` index, check constraints and max lengths are in the mapping and the migration. A violation → 409, but the normal duplicate path returns "already checked in" before any violation (`DAT-05`, R83). `ICheckInRepository` extends `IRepository<T>`, and writes use `ExecuteInTransactionAsync` (`DAT-01`). The migration is additive and not auto-applied in Production (`DAT-03`). Seed data is idempotent and only for Development and Testing (`DAT-06`, R93). | ✅ |
| **V. Uniform API Contract** | Kebab-case plural resources nested at most two levels under events (`/events/{eventId}/check-ins`), with `attendance` and `ticket-lookups` as explicit non-CRUD resources (`API-02`, `API-14`, R87). Check-in → 201 with `Location` pointing at the event's check-in list, because there is no single-check-in GET to point at; the lookup → 200 (`API-15`, R87). The envelope comes from the existing filter (`API-05`). Errors are ProblemDetails from the central handler, which gains the five refusal types (404 / 422) (`API-06`, `API-07`, R84). Every request is validated with FluentValidation, with the rules repeated in Domain (`API-04`). The history is paged by cursor with default 20 and max 100, an ID tie-break, an allow-list of query parameters and 400 for unknown ones (`API-09`, `API07.PAG`, `API08`, R88). Check-in follows `API-10` exactly through the existing middleware. OpenAPI documents the `Idempotency-Key` header and the refusal responses (`API-03`). | ✅ |
| **VI. Observable & Resilient Operations** | Logging only through `ILogger<T>` source-generated messages, with the reason, the correlation ID and the masked code prefix, never the full code (`OBS-01`, `OBS-02`). Database spans come from Npgsql instrumentation, and a `checkins` counter by result joins the existing meter (`OBS-05`). Every async method forwards `CancellationToken`, and CA2016 stays an error. A request cut by shutdown or a disconnect rolls back whole, so it has no effect (`OBS-06`, R96). No background work (`INT-01` is unchanged) and no outbound call (`INT-03` not touched). Readiness is unchanged (`OBS-04`). | ✅ |
| **VII. Verified Quality & Delivery** | New typed options `CheckIn` and `RateLimiting:CheckIn`, validated at startup (`CB-04`). No package change (`CB-08`). Format and 0 warnings (`CB-06`, `CB-07`). Unit tests for the aggregate, the code format, the refusal order and the services keep Domain + Application coverage ≥ 80 % (`TST-01`, `TST-02`). Integration tests on Testcontainers cover every endpoint, the migration, concurrency and the error format (`TST-03`). README, `docs/architecture.md` and ADRs 0022–0023 are updated (`DEL-05`), and so is the compliance report (`OPS-04`). No `.env.example` change: no new secret (`CB-05`). | ✅ |
| **VIII. Frontend Apps** | N/A: backend-only feature. The check-in contract, the refusal `type`s and the `Idempotency-Key` behaviour are what the 010 door check-in app will use through the generated client. | N/A |
| **Stack table** | Every choice comes from the Effective Answers: module CheckIns (`A02`), idempotency keys, rate limiting, pagination with cursor for check-in history (`API07.*`, `API08`), EF Core + PostgreSQL + migrations (`D01`–`D03`), UUID v7, stamps and concurrency (`D04`–`D07`), permission policies (`I02`), shared DB + `TenantId` (`I04`), audit (`SEC04`). Hard delete is the `D05` default for entities other than events and orders, but a check-in has no delete path at all. | ✅ |
| **Phase 2 / 3 deferrals** | No real-time attendance (`INT-07`): the summary is read on demand, and `ICheckInService.AdmitAsync` is where an `ICheckInNotifier` would be called later. No cache (`INT-04`): the summary is behind `ICheckInRepository.GetAttendanceAsync`, the seam for a cached decorator with tenant-scoped keys. No notifications (`INT-06`). No client credentials (`SEC-03`): the service takes the signed-in staff member as actor, so scanner devices can be added later by mapping a client to an actor without changing the contract. | ✅ |

**Gate result (pre-research)**: PASS against constitution v1.1.1. The 002 entry (externally assigned
`Organizer.Id`) and the 003/004 entry (raw row-lock SQL outside the EF tenant filter) are carried
forward, and the 003/004 entry is extended to the new ticket lock below.

**Gate result (post-design re-check)**: PASS. [data-model.md](data-model.md) keeps `TenantId`, buyer
data and full ticket codes out of every response. [contracts/](contracts/) give every new operation its
permission, its idempotency behaviour and its 400/404/422/429 outcomes. The two choices that go beyond
the spec's wording are recorded in research, and need no spec change: refusals use 422 and 404 rather
than 409 (R84), and the lookup is a POST so the code stays out of URLs (R87). Neither contradicts an
FR.

## Checklist items exercised by this feature

| Area | Items | Evidence added | Status change |
|---|---|---|---|
| API | API-10 | Check-in uses the existing middleware: replay of successes and refusals, 422, concurrent 409, cross-caller tests | evidence |
| Security | SEC-06 | Tenant-scoped ticket, event and check-in access; foreign data answers like unknown data; SC-504 tests | evidence |
| Security | SEC-07 | `check-in.admitted` audit record in the same save; refused scans write none; SC-506 tests | evidence |
| Security | SEC-02, SEC-05 | 2 permissions, any-of lookup policy, role table; `ticketCode` masked; SC-507 scan | evidence |
| API | API-01, API-04, API-05, API-06, API-07, API-09, API-11, API-14, API-15 | CheckIns follow the events pattern; validators; envelope; refusal ProblemDetails; cursor paging and allow-lists; `check-in` rate limit; resource naming | evidence |
| Data | DAT-01, DAT-04, DAT-05, DAT-06 | Repository and transaction; unique ticket constraint and its backstop test; seed check-ins | evidence |
| Testing | TST-03, TST-04, TST-05 | New integration tests; matrix covers 4 operations; no architecture rule change | evidence |
| Delivery / Ops | CB-04, DEL-05, OPS-04 | New validated options; ADRs 0022–0023, README, architecture doc, report | evidence |

## Project Structure

### Documentation (this feature)

```text
specs/006-check-in/
├── spec.md
├── plan.md                        # This file
├── research.md                    # Phase 0 decisions (R82–R96)
├── data-model.md                  # CheckIn entity, derived ticket state, attendance, options, seed data
├── quickstart.md                  # Validation guide
├── contracts/
│   ├── check-ins-api.md           # POST/GET /api/v1/events/{eventId}/check-ins, refusals, idempotency
│   ├── attendance-and-lookup-api.md  # GET attendance, POST ticket-lookups
│   └── permissions-and-audit.md   # Role table, any-of policy, check-in rate limit, audit action
├── checklists/
│   └── requirements.md
└── tasks.md                       # Phase 2 (/speckit-tasks; not created here)
```

### Source Code (repository root)

> **Layout:** paths are relative to `backend/` unless they start with `docs/` or `specs/`.
> New files are marked `+` and changed files `~`.

```text
src/
├── Acme.Ticketing.Domain/
│   ├── CheckIns/CheckIn.cs                      + aggregate (IRecordsAuditEvents): Record(...) with gate trimming, no update path
│   ├── CheckIns/TicketCodeFormat.cs             + Normalize / TryNormalize (trim, upper-case, Crockford aliases, length, alphabet) and Mask (4-char prefix)
│   └── CheckIns/CheckInRefusal.cs               + enum and exception types: CodeNotRecognized, NotOpen, WrongEvent, AlreadyCheckedIn, TicketVoid
├── Acme.Ticketing.Application/
│   ├── Abstractions/ITicketCodeGenerator.cs     (unchanged; the format class shares its alphabet constant)
│   ├── Identity/Permissions.cs                  ~ check-ins:write, check-ins:read, CheckInsLookup (policy name only)
│   ├── Identity/RolePermissions.cs              ~ FR-516 table
│   ├── Common/CursorPage.cs                     + CursorPage<T>, ICursorPagedResult, opaque cursor codec (time + id)
│   ├── CheckIns/ICheckInRepository.cs           + LockTicketAsync, FindForTicketAsync, Add, SearchAsync (cursor), GetAttendanceAsync, LookupAsync
│   ├── CheckIns/CheckInService.cs               + AdmitAsync: refusal order, period, transaction
│   ├── CheckIns/CheckInQueryService.cs          + list, attendance, lookup
│   ├── CheckIns/CheckInModels.cs, ListCheckInsQuery.cs, CheckInMapper.cs  +
│   ├── CheckIns/CheckInOptions.cs               + OpenBeforeStartMinutes, CloseAfterEndMinutes (validated)
│   └── DependencyInjection.cs                   ~ services, options
├── Acme.Ticketing.Infrastructure/
│   ├── Persistence/
│   │   ├── Configurations/CheckInConfiguration.cs      +
│   │   ├── Repositories/CheckInRepository.cs           + ticket FOR UPDATE, attendance grouped query, cursor query
│   │   ├── Migrations/<ts>_AddCheckIns.cs              + table, unique index, list index, append-only trigger
│   │   ├── Seeding/DevDataSeeder.cs                    ~ check-ins for sample tickets
│   │   └── TicketingDbContext.cs                       ~ DbSet
│   └── DependencyInjection.cs                   ~ repository
└── Acme.Ticketing.Api/
    ├── Controllers/V1/CheckInsController.cs     + POST/GET /api/v1/events/{eventId}/check-ins
    ├── Controllers/V1/AttendanceController.cs   + GET /api/v1/events/{eventId}/attendance
    ├── Controllers/V1/TicketLookupsController.cs + POST /api/v1/events/{eventId}/ticket-lookups
    ├── Contracts/CheckIns/*.cs                  + CheckInRequest, TicketLookupRequest, ListCheckInsRequest + validators
    ├── Mapping/CheckInsApiMapper.cs             +
    ├── Infrastructure/EnvelopeResultFilter.cs, Envelope.cs  ~ cursor meta (pageSize, nextCursor, hasMore)
    ├── Infrastructure/GlobalExceptionHandler.cs, ProblemTypes.cs  ~ the five refusals (404 / 422) with their extension members
    ├── Security/RateLimitingOptions.cs, RateLimitingSetup.cs  ~ "check-in" policy (120 / 60 s)
    ├── Security/AuthorizationSetup (policy registration)       ~ any-of lookup policy
    ├── Observability/SensitiveDataMasking.cs, Options/LoggingMaskOptions.cs  ~ ticketCode
    ├── Observability/(meter)                    ~ checkins counter by result
    ├── OpenApi/…                                ~ refusal responses on check-in operations
    └── Acme.Ticketing.Api.http                  ~ check-in, list, attendance, lookup requests

tests/
├── Acme.Ticketing.UnitTests/
│   ├── Domain/CheckIns/CheckInRecordTests.cs, TicketCodeFormatTests.cs  +
│   ├── Application/CheckIns/CheckInServiceTests.cs  + refusal order, period edges, gate
│   ├── Application/CheckIns/CheckInQueryServiceTests.cs, CursorPageTests.cs  +
│   └── Application/Identity/RolePermissionsTests.cs  ~ FR-516 table
├── Acme.Ticketing.IntegrationTests/
│   ├── CheckIns/CheckInTests.cs                    + US1 scenarios 1–6
│   ├── CheckIns/CheckInIdempotencyTests.cs         + US2 scenarios 1–8
│   ├── CheckIns/CheckInConcurrencyTests.cs         + SC-501, SC-508
│   ├── CheckIns/ListCheckInsTests.cs               + US3 list, filters, cursor stability
│   ├── CheckIns/AttendanceTests.cs                 + US3 summary, refunded-after-check-in
│   ├── CheckIns/TicketLookupTests.cs               + US3 lookup
│   ├── CheckIns/CheckInPeriodTests.cs              + FR-503 with FakeTimeProvider
│   ├── CheckIns/CheckInBackstopTests.cs            + raw insert of a second check-in → unique violation; update/delete refused by trigger
│   ├── CheckIns/CheckInTenantIsolationTests.cs     + SC-504
│   ├── Security/AuthorizationMatrixTests.cs        ~ expected permission per new route
│   ├── Security/RolePermissionTests.cs             ~ door staff gain only the two new permissions
│   ├── Security/SensitiveDataScanTests.cs          ~ SC-507
│   ├── Security/RateLimitingTests.cs               ~ check-in policy
│   ├── Audit/AuditTrailTests.cs                    ~ SC-506
│   ├── Persistence/MigrationTests.cs, DevDataSeederTests.cs  ~
│   ├── OpenApi/CheckInOpenApiTests.cs              + Idempotency-Key header, refusal responses
│   ├── Performance/CheckInPerformanceTests.cs      + SC-503
│   └── Infrastructure/ApiFactory.cs, TestTokens.cs, CheckInTestHelpers.cs  ~ door-staff tokens, paid-ticket helper
└── Acme.Ticketing.ArchitectureTests/LayerDependencyTests.cs  (no change)

docs/
├── architecture.md                          ~ CheckIns module, ticket lock order, check-in sequence
├── adr/0022-check-in-as-append-only-record.md  +
├── adr/0023-cursor-paging-and-refusal-statuses.md  +
└── compliance-report.md                     ~ evidence rows for the exercised items
README.md                                    ~ permissions, routes, settings, refusal types
```

**Structure Decision**: Keep the four Clean Architecture projects and three test projects. Check-ins
get their own Domain folder `CheckIns/`: they reference tickets only by ID, so they are a separate
aggregate and not part of `Orders/`. The check-in write path is one Application service with one
Infrastructure repository, and the idempotency middleware is reused as it is.

## Key design notes

- **Write path** (`ExecuteInTransactionAsync`, request token):
  1. Normalize the code; a malformed one is "code not recognized" without a query.
  2. Find the ticket (`tickets` joined to its order line for the ticket type) through the tenant
     filter; none → code not recognized.
  3. Find the event with the soft-delete filter off: not found → 404 (another organizer's or an
     unknown event, FR-515); deleted, or the period not open at `TimeProvider.GetUtcNow()` → not open.
  4. Ticket event ≠ route event → wrong event (names the ticket's event).
  5. `SELECT … FROM tickets WHERE id = @id AND tenant_id = @tenant FOR UPDATE`; re-read the ticket
     status; find the check-in by `ticket_id` → already checked in (time, gate, staff name).
  6. Ticket void → void.
  7. `CheckIn.Record(...)` → add → save (audit record in the same save) → 201.
  Steps 1–4 sit before the lock, so refusals that don't need it never take it. Step 5 is the only
  lock. The order is exactly FR-502's.
- **Lock order**: event (no lock; read only) → ticket (`FOR UPDATE`). A refund takes order `FOR UPDATE`
  and then updates that order's tickets. A check-in takes only a ticket lock and never an order lock,
  so the two can't deadlock: whichever commits first, the other sees its result (a refund after a
  check-in leaves the check-in on record; a check-in after a refund sees `void`).
- **Derived state**: "checked in" is a LEFT JOIN from `tickets` to `check_ins` on `ticket_id`.
  Nothing writes to `tickets` or `orders` when a ticket is checked in, so feature 004's order
  queries, effective-status SQL and refund path are untouched.
- **Staff identity**: `ICurrentUser.UserId` and `DisplayName` at the time are copied into the row;
  later name changes don't alter history (spec edge case).
- **Time**: the check-in time and the period use `TimeProvider`, never a client value. Tests use
  `FakeTimeProvider` to cross the period edges.
- **Repeat marking**: the middleware's `Idempotency-Replayed` header marks a repeat, as in 004.

## Complexity Tracking

The 002 entry (`Organizer.Id` not UUID v7) is unchanged and not repeated. The 003/004 entry (raw
row-lock SQL outside the EF Core named `Tenant` filter) is carried forward and extended:

| Violation | Why Needed | Simpler Alternative Rejected Because |
|---|---|---|
| Raw SQL that doesn't go through the EF Core named `Tenant` query filter (constitution II): the ticket `FOR UPDATE` lock in the check-in write path | A row lock can't be expressed in LINQ. The statement names `tenant_id = @tenant` from `ITenantContext` explicitly and returns only existence. The tracked loads that follow go through the normal filters. `CheckInTenantIsolationTests` checks that another organizer's ticket id gets the same answer as an unknown one and takes no lock. | Relying on the unique index alone would make the losing parallel request fail with a unique violation (409), which can't be told apart from a "conflict" for the same key and can't carry the "already checked in" details without a second round trip in a fresh transaction (R83). |
