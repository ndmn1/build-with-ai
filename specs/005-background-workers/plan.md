# Implementation Plan: Background Workers

**Branch**: `005-background-workers` | **Date**: 2026-12-05 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `specs/005-background-workers/spec.md`

## Summary

Three in-process jobs run inside the existing service: **order expiry** (records `expired` for unpaid
orders past their hold), **payment settlement** (resolves unknown or stale payment, refund and reversal
attempts with the provider, and reverses late charges) and **idempotency purge** (deletes finished,
expired records in bounded chunks). Each job is a class in Application behind `IBackgroundJob`, run by
one Infrastructure `BackgroundService` per job (research R68). A run starts only after the host has
finished its start-up checks, and not at all in a copy with `Jobs:Enabled=false`.

The jobs contain **no order rules** (R71). The resolution code of feature 004 moves unchanged from
`OrderService` into an Application class `OrderSettlement`, which the request paths and the jobs both
call, and which gains `ExpireAsync`. Every change is made under the order's `FOR UPDATE` lock and
re-checks what it finds, so a job and a request that reach one order together produce one change.
Each item runs in its own DI scope with the organizer's `TenantContext` and the `system` actor, so
audit records, filters and correlation IDs behave as for a request (R70, R80).

Copies coordinate through one table, `job_leases`: an atomic acquire that checks both the lease and the
next due time, renewal after every item, release at the end of a run (R69). An item that fails is
retried behind healthy ones with a growing wait and a marked error log after five consecutive failures
(the clarification, R72); a run that fails as a whole is retried with growing waits, then reported and
left to the next due time (R73). Shutdown stops between items and cancels the current one, which is safe
because every step is a transaction or a read, or was already committed as `pending` (R74).

Visibility is logs and metrics only: structured run summaries, two `ALERT` error events, and an OpenTelemetry
meter whose only tag is the job name (R78). Readiness is untouched (R79). Settings are one validated
`Jobs` section (R77). Decisions and alternatives: [research.md](research.md) (R68–R81).

## Technical Context

**Language/Version**: C# 14 / .NET 10 (LTS), SDK pinned in `global.json` (unchanged)

**Primary Dependencies**: as in 004. **No new package.** `BackgroundService` is in
`Microsoft.Extensions.Hosting`, already referenced by Infrastructure; `System.Diagnostics.Metrics` is in
the framework; the Api already references OpenTelemetry. The lock files do not change.

**Storage**: PostgreSQL 18 via EF Core 10. One additive migration `AddBackgroundJobs`: tables
`job_leases` and `job_item_failures`, partial indexes `ix_orders_hold_expires_at_awaiting` and
`ix_payments_in_flight`. Existing tables don't change (data-model.md). Lease acquisition, item-failure
upserts and the purge are raw SQL in Infrastructure; discovery is LINQ with the `Tenant` filter ignored
for an ID-only projection (Complexity Tracking).

**Testing**: xUnit v3, NSubstitute, Shouldly, Testcontainers.PostgreSql, Respawn, ArchUnitNET,
`FakeTimeProvider` (unchanged). The test list is in research R81. Jobs are driven directly with a fake
clock; only scheduling tests start the hosted services. `ApiFactory` turns `Jobs:Enabled` off so the 943
existing integration tests are unaffected.

**Target Platform**: Linux container (chiseled, non-root), unchanged. No new port, no new process.

**Project Type**: Web service (REST API) with in-process background jobs, single backend solution

**Performance Goals**: SC-401: expiry within 2 minutes of the hold end (default interval 60 s, skew
tolerance 5 s). SC-406: with 100 000 expired idempotency records and 10 000 expired orders waiting,
request p95 stays within 10 % (`Category=Performance`, local only). Purge chunks of 500 rows, each a short
transaction; item jobs hold one order lock at a time, for one short transaction, and no transaction is open
during a provider call (004 rule, kept).

**Constraints**: 0 build warnings. A job never contains an order rule. No job writes outside the order's
tenant scope, and no job log, metric tag or audit record contains a buyer name or email, a payment token or
a stored response body. `Jobs:LeaseSeconds` > 2 × `Payments:TimeoutSeconds` + 10, checked at start. A
disabled or failing job never changes readiness. Switching a job off never makes the service wrong
(feature 004 stays correct without any job).

**Scale/Scope**: 3 jobs, 2 new tables, 2 partial indexes, 1 new settings section (`Jobs`, 3 per-job
subsections), 1 migration, 2 ADRs, 1 operations doc. No endpoint, no permission and no OpenAPI change.
One checklist item moves to Pass: `INT-01`. `OBS-06` gains evidence.

No `NEEDS CLARIFICATION` remains. All open choices are resolved in [research.md](research.md).

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Principle | How this plan complies | Status |
|---|---|---|
| **I. Clean Architecture & One Composition Root** | The jobs, `ItemJob`, `OrderSettlement`, options, `JobBackoff`, `JobTelemetry` and the store interfaces (`IJobLeaseStore`, `IJobWorkSource`, `IJobItemFailureStore`, `IIdempotencyPurger`, `ITenantScopeFactory`, `ICorrelationContextWriter`) are in Application, with no reference to hosting or the database. `JobHostedService`, the four EF stores, `TenantScopeFactory`, the two entities with their configurations and the migration are in Infrastructure. The Api only adds a meter and implements `ICorrelationContextWriter` on its existing `CorrelationContext`. Registrations go through `AddApplication()` (jobs, options) and `AddInfrastructure()` (`AddJobs()`), so `Program.cs` is unchanged (`CB-03`). No mapper is needed: no request or response DTO exists. The ArchUnitNET rules gain one: Application's `Jobs` namespace does not reference `Microsoft.Extensions.Hosting` (`TST-05`). | ✅ |
| **II. Tenant Isolation (NON-NEGOTIABLE)** | Every item runs in a scope whose `TenantContext` is set to the order's organizer before any data access, so the `Tenant` filter, tenant stamping and the audit record's tenant all apply (`SEC-06`). Cross-tenant access is limited to two places, both justified in Complexity Tracking: ID-only discovery and the purge's `DELETE`. `job_item_failures` is `ITenantOwned`. Job metrics and logs carry the tenant ID only in item-failure log lines, never as a metric tag. `TST-04`: there is no endpoint, so the matrix is not extended; `JobTenantScopeTests` proves with two organizers that each change lands in its own tenant, that a failure in one does not touch the other, and that the audit tenant is the order's. | ✅ |
| **III. Secure by Default** | No new endpoint or permission, so no new authorization surface. No new secret: `Jobs` holds no credential (`SEC-04`). Job logs hold identifiers only, and the existing masking stays on; a scan test covers buyer name, email, token and response body (`SEC-05`, FR-410). The purge never reads `response_body`. No card data is touched. | ✅ |
| **IV. Audit Trail & Data Integrity** | Order changes by a job use the 004 audit actions, written in the same save by the existing interceptor with the `system` actor and the order's tenant (`SEC-07`). The two new entities derive from `Entity` (UUID v7, stamps, version) and write them in their raw statements (`D04`, `D06`, `D07`). PKs, the unique indexes (`ux_job_leases_name`, `(tenant_id, job_name, item_id)`), FKs, check constraints and max lengths are in mappings and the migration (`DAT-05`). The migration is additive and not auto-applied in Production (`DAT-03`). No seed data. `job_leases` and `job_item_failures` are system plumbing: hard delete (`D05`), no audit rows. | ✅ |
| **V. Uniform API Contract** | N/A for endpoints: none is added or changed, and the OpenAPI document is unchanged. The idempotency retention rule of `API-10` is kept by the purge (a purged key is a new request, an in-progress key is never purged). | N/A |
| **VI. Observable & Resilient Operations** | `INT-01` is delivered here: in-process hosted service, own DI scope per run and per item, correlation ID in every log line of a run, run retry limit with growing waits, clean stop on shutdown (`B01`). Logging through `ILogger<T>` source-generated messages, no interpolation (`OBS-01`). The run's correlation ID is also the audit record's (`OBS-02`). Existing OpenTelemetry gets the job meter; discovery and item SQL appear as Npgsql spans, provider lookups as HttpClient spans (`OBS-05`). Every async call forwards the token and CA2016 stays an error; shutdown is covered by R74 and `ShutdownTests` within the 30-second `HostOptions.ShutdownTimeout` (`OBS-06`). Readiness is deliberately independent of jobs (`OBS-04`, R79). The provider calls keep `INT-03`'s per-call timeout, which is the spec's FR-416 limit. | ✅ |
| **VII. Verified Quality & Delivery** | New typed options `Jobs` (+ per-job), validated at start, every failure naming the full key, plus the cross-setting lease rule (`CB-04`). No package change, so no lock-file change (`CB-08`). Format and 0 warnings (`CB-06`, `CB-07`). Unit tests on the job loop, backoff, options and settlement keep Domain + Application coverage ≥ 80 % (`TST-01`, `TST-02`). Integration tests on Testcontainers cover each job, both copies, shutdown, settings, readiness and the migration (`TST-03`). README (settings, jobs), `docs/architecture.md`, ADRs 0020–0021, `docs/operations/jobs.md` and the compliance report (`INT-01` → Pass, `OBS-06` evidence) are updated (`DEL-05`, `OPS-04`). No new local dependency (`DEL-01`). | ✅ |
| **VIII. Frontend Apps** | N/A: backend-only feature. | N/A |
| **Stack table** | Every choice comes from the Effective Answers: in-process hosted worker (`B01`), PostgreSQL + EF Core + migrations (`D01`–`D03`), UUID v7, stamps, concurrency (`D04`–`D07`), Serilog and OpenTelemetry (`O01`, `O02`), `X-Correlation-ID` (`O03`), xUnit/NSubstitute/Testcontainers (`T01`–`T03`). No scheduler library (the other `B01` options are not chosen). | ✅ |
| **Phase 2 / 3 deferrals** | No queue (`INT-02`): `IJobWorkSource` returns `(tenant, id)` pairs and `IOrderSettlement` is the handler, so a queue can publish and consume them without touching the rules. No cache or lock service (`INT-04`): `IJobLeaseStore` is the seam for a Redis lease. No notifications (`INT-06`): the jobs' `Changed` results are where an `IOrderNotifier` would be called. No real-time (`INT-07`). No client credentials (`SEC-03`). `OPS-03` alerts: the two `ALERT` events and the metrics are the inputs a later alert setup uses; this feature adds only `docs/operations/jobs.md`. | ✅ |

**Gate result (pre-research)**: PASS against constitution v1.1.1. The 002, 003 and 004 Complexity Tracking
entries (externally assigned `Organizer.Id`, raw lock SQL outside the tenant filter, GET that resolves
payments) are carried forward. The 004 entry about GET is **narrowed** by this feature: the worker now
settles unknown payments, and the GET keeps resolution only as the fallback for an order opened before
the next run.

**Gate result (post-design re-check)**: PASS with the justified deviations below.
[data-model.md](data-model.md) adds no API field. [contracts/](contracts/) fix discovery, handling, the
lease rules, the telemetry names and the settings. Two spec points were interpreted and are flagged for
review in the report: the "database clock" wording (R75) and the strict reading of FR-411 for discovery
(Complexity Tracking).

## Checklist items exercised by this feature

| Area | Items | Evidence added | Status change |
|---|---|---|---|
| Integration | INT-01 | Three jobs on hosted services with a scope per run and per item, correlation ID, run retry, clean stop; `JobHostedService` tests, `ShutdownTests`, `TwoCopiesTests` | Pending → **Pass** |
| Observability | OBS-01, OBS-02, OBS-04, OBS-05, OBS-06 | job log messages and scope; audit correlation; readiness unaffected; job meter; shutdown within the timeout with a job running | evidence |
| Security | SEC-05, SEC-06, SEC-07 | no personal data in job output; tenant scope per item; system actor and tenant on audit records | evidence |
| Data | DAT-03, DAT-05 | additive migration; constraints on the new tables | evidence |
| API | API-10 | purge keeps the retention rule, never deletes in-progress claims | evidence |
| Testing | TST-01, TST-02, TST-03, TST-05 | new unit and integration tests; coverage gate; architecture rule | evidence |
| Delivery / Ops | CB-04, DEL-05, OPS-04 | validated `Jobs` options; ADRs 0020–0021, README, architecture, operations doc, report | evidence |

## Project Structure

### Documentation (this feature)

```text
specs/005-background-workers/
├── spec.md
├── plan.md                        # This file
├── research.md                    # Phase 0 decisions (R68–R81)
├── data-model.md                  # Tables, indexes, job abstractions, run and item flow, rules by order state
├── quickstart.md                  # Validation guide
├── contracts/
│   ├── jobs-settings.md           # Jobs settings, ranges, start-up validation, switches
│   ├── job-coordination.md        # Lease and schedule, run retry, item order and backoff, shutdown
│   ├── job-telemetry.md           # Log events, ALERT events, metrics, operator questions
│   └── order-settlement.md        # Discovery queries, handling, postconditions, idempotency purge
├── checklists/
│   └── requirements.md
└── tasks.md                       # Phase 2 (/speckit-tasks; not created here)
```

### Source Code (repository root)

> **Layout:** paths are relative to `backend/` unless they start with `docs/` or `specs/`.
> New files are marked `+` and changed files `~`.

```text
src/
├── Acme.Ticketing.Domain/                            (no change: the rules already exist in Order)
├── Acme.Ticketing.Application/
│   ├── Abstractions/ICorrelationContextWriter.cs     + Use(string); implemented by the Api's CorrelationContext
│   ├── Jobs/IBackgroundJob.cs, JobRun.cs, JobRunResult.cs, JobDefinition.cs  +
│   ├── Jobs/ItemJob.cs                               + discover → scope → handle → classify → record; lease renewal; shutdown between items
│   ├── Jobs/ExpireOrdersJob.cs, SettlePaymentsJob.cs, PurgeIdempotencyJob.cs  +
│   ├── Jobs/JobsOptions.cs, JobOptions.cs            + section Jobs and per-job subsections, validators
│   ├── Jobs/JobBackoff.cs, JobTelemetry.cs           + pure backoff functions; Meter and instruments
│   ├── Jobs/IJobLeaseStore.cs, IJobWorkSource.cs, IJobItemFailureStore.cs, IIdempotencyPurger.cs, ITenantScopeFactory.cs  +
│   ├── Orders/IOrderSettlement.cs, OrderSettlement.cs  + moved from OrderService: ResolvePendingPaymentAsync, Apply, SendReversalAsync; new ExpireAsync; returns SettlementResult
│   ├── Orders/OrderService.cs                        ~ delegates resolution to IOrderSettlement (behaviour unchanged)
│   ├── Orders/OrderAdminService.cs                   ~ calls IOrderSettlement
│   └── DependencyInjection.cs                        ~ jobs, settlement, options
├── Acme.Ticketing.Infrastructure/
│   ├── Jobs/JobHostedService.cs                      + start gate, acquire/sleep loop, run retry, release, shutdown
│   ├── Jobs/JobLease.cs, JobItemFailure.cs           + entities
│   ├── Jobs/EfJobLeaseStore.cs                       + atomic acquire (lease + next due, database clock), renew, release
│   ├── Jobs/EfJobWorkSource.cs                       + discovery queries (ID-only, Tenant filter ignored)
│   ├── Jobs/EfJobItemFailureStore.cs                 + upsert with backoff, clear, delete stale
│   ├── Jobs/EfIdempotencyPurger.cs                   + chunked DELETE … FOR UPDATE SKIP LOCKED
│   ├── Jobs/TenantScopeFactory.cs                    + new scope, TenantContext.Use, correlation
│   ├── Jobs/JobsServiceCollectionExtensions.cs       + AddJobs(): stores, one JobHostedService per enabled job
│   ├── Persistence/Configurations/JobLeaseConfiguration.cs, JobItemFailureConfiguration.cs  +
│   ├── Persistence/Configurations/OrderConfiguration.cs, OrderPartsConfiguration.cs  ~ the two partial indexes
│   ├── Persistence/Migrations/<ts>_AddBackgroundJobs.cs  +
│   ├── Persistence/TicketingDbContext.cs             ~ DbSets
│   └── DependencyInjection.cs                        ~ AddJobs()
└── Acme.Ticketing.Api/
    ├── Middleware/CorrelationContext.cs              ~ also implements ICorrelationContextWriter
    ├── Observability/OpenTelemetrySetup.cs           ~ .AddMeter("Acme.Ticketing.Jobs")
    ├── Options/TimeoutOrderValidator.cs              ~ Jobs:LeaseSeconds rule (or a sibling validator for JobsOptions)
    ├── DependencyInjection.cs                        ~ writer registration
    ├── appsettings.json                              ~ Jobs defaults
    └── Acme.Ticketing.Api.http                       (no change)

tests/
├── Acme.Ticketing.UnitTests/
│   ├── Application/Jobs/JobBackoffTests.cs, JobsOptionsValidatorTests.cs, ItemJobTests.cs, ExpireOrdersJobTests.cs, SettlePaymentsJobTests.cs, PurgeIdempotencyJobTests.cs  +
│   └── Application/Orders/OrderSettlementTests.cs    + / moved resolution tests (unchanged assertions)
├── Acme.Ticketing.IntegrationTests/
│   ├── Jobs/JobLeaseStoreTests.cs                    + acquire, not due, held, takeover, release, 50-round race
│   ├── Jobs/OrderExpiryJobTests.cs                   + US1-1, skew tolerance, in-flight charge, backlog oldest first, tenant of audit
│   ├── Jobs/PaymentSettlementJobTests.cs             + US1-2 to US1-6, late charge, refund unknown, one refund per order
│   ├── Jobs/SettlementParityTests.cs                 + SC-404: job vs GET on the same scenarios
│   ├── Jobs/IdempotencyPurgeJobTests.cs              + US2, SC-405, bounded chunks, SKIP LOCKED, stale failure rows
│   ├── Jobs/TwoCopiesTests.cs                        + SC-403: two hosts, 100 runs
│   ├── Jobs/PoisonItemTests.cs                       + SC-408: backoff, order, batch of 1, alert at threshold
│   ├── Jobs/ShutdownTests.cs                         + SC-407: 50 stop-in-the-middle iterations, next start completes
│   ├── Jobs/JobSettingsTests.cs                      + disabled job, API-only copy, invalid values name the key
│   ├── Jobs/JobReadinessTests.cs                     + FR-423
│   ├── Jobs/JobLogScanTests.cs                       + SC-409
│   ├── Jobs/JobTenantScopeTests.cs                   + two organizers
│   ├── Jobs/JobMigrationTests.cs                     + tables, indexes, constraints (or MigrationTests ~)
│   ├── Performance/JobsPerformanceTests.cs           + SC-406 (Category=Performance)
│   └── Infrastructure/ApiFactory.cs                  ~ Jobs:Enabled=false by default; JobsApiFactory + helpers
└── Acme.Ticketing.ArchitectureTests/LayerDependencyTests.cs  ~ Application Jobs ↛ Microsoft.Extensions.Hosting

docs/
├── architecture.md                                   ~ Jobs section, run and lease diagram
├── adr/0020-in-process-jobs-with-database-lease.md   +
├── adr/0021-shared-settlement-and-item-backoff.md    +
├── adr/0017-idempotency-keys.md                      ~ purge now delivered by feature 005 (R76)
├── (specs/004-orders-and-payments/contracts/idempotency.md  ~ same wording update)
├── operations/jobs.md                                + settings, metrics, alerts, how to switch a job off
└── compliance-report.md                              ~ INT-01 → Pass; OBS-06 evidence; test counts
README.md                                             ~ Jobs settings table, structure, commands
```

**Structure Decision**: Keep the four Clean Architecture projects and three test projects. Job logic and
its interfaces are one Application folder `Jobs/`, because they form one concept; scheduling and storage
are Infrastructure `Jobs/`, the only place that knows about hosting and PostgreSQL. Order settlement stays
in `Orders/`, because it is order behaviour that the jobs reuse.

## Key design notes

- **Lock order is unchanged.** Jobs take only the order `FOR UPDATE` lock (as 004's resolution does), never
  the event or ticket type locks, so they cannot deadlock with purchases, payments, 003 writes or event
  delete. Placing an order is the only action that increases sold + held, and a job never places one.
- **Refactor first, jobs second.** The first implementation step moves the resolution code into
  `OrderSettlement` with the 004 tests unchanged. It is a mechanical move. Only then are the jobs added, so
  a regression in 004 behaviour is caught before any job exists.
- **Item scope.** `ITenantScopeFactory.RunAsync(tenantId, correlationId, work)` creates a scope from the
  root provider, calls `TenantContext.Use(tenantId)` and `ICorrelationContextWriter.Use(correlationId)`,
  runs `work` and disposes the scope. `CurrentUser` is left unset (= `system`).
- **Errors are classified once**, in `ItemJob`: `SettlementResult` values, `ConflictException` with
  `IsConcurrentChange` (skipped), `OperationCanceledException` while the token is cancelled (aborted, not a
  failure), anything else (item failure). A failed *recording* of a result is a run failure.
- **Time**: order rules use `TimeProvider` minus `Jobs:ClockSkewToleranceSeconds`; leases and schedules use
  the database clock; the purge uses `TimeProvider` like the store that wrote the times (R75, R76).
- **Start order and tests**: `JobHostedService` waits for `ApplicationStarted`. In integration tests that
  start a host with jobs on, the test waits on the lease row or a log sink, not on `Task.Delay`.
- **Spec wording flagged, not changed**: the spec's "database clock the other features already use" does not
  match 004 (it uses `TimeProvider`); R75 keeps 004 and meets the edge case's intent with a tolerance. No
  spec edit is made here, and the user decides whether to amend the edge-case text.

## Complexity Tracking

The 002, 003 and 004 entries are unchanged and not repeated, except that the 004 "GET resolves payments"
entry is narrowed as stated in the gate result. New:

| Violation | Why Needed | Simpler Alternative Rejected Because |
|---|---|---|
| Discovery reads across organizers: `EfJobWorkSource` ignores the named `Tenant` filter (constitution II; spec FR-411 says a job must not read across organizers inside one unit of work) | A job has to find the due orders of *all* organizers, oldest first and limited to a batch, in one pass (FR-416). The query is read-only, runs in a scope with no tenant and no transaction (no unit of work), projects only `(tenant_id, id)`, keeps the soft-delete filter, and every item is then handled in its own tenant scope. `JobTenantScopeTests` asserts that no personal field is selected and that each change lands in its own tenant. | Looping over organizers with the filter on needs one query per organizer per run and breaks "oldest first" and the batch limit across the run. Loading whole orders would move personal data into a cross-tenant read. |
| Raw SQL without the tenant filter in `EfJobLeaseStore` (global table, no tenant), `EfJobItemFailureStore` (names `tenant_id` explicitly) and `EfIdempotencyPurger` (deletes expired rows of every organizer) | The lease is global by nature. The failure upsert needs `ON CONFLICT`. The purge is a `DELETE … FOR UPDATE SKIP LOCKED` over expired rows in chunks, which LINQ can't express and which must not load rows (it would read `response_body`). Each statement is narrow, and tests cover them against PostgreSQL. | EF `ExecuteDeleteAsync` can't use `SKIP LOCKED` and would wait on locked rows or load a subquery. Loading rows to delete them would read stored responses. |
| Spec "database clock" wording is not followed literally for order times (R75) | FR-404 needs job and request to decide identically, and 004's domain methods take `now` from `TimeProvider`. A skew tolerance meets the edge case's intent. | Moving order times to the database clock rewrites 004, its domain purity and its tests for a few seconds of skew. |
