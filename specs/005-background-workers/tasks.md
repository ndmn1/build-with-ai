---

description: "Task list for feature 005: Background Workers"
---

# Tasks: Background Workers

**Input**: Design documents from `specs/005-background-workers/`

**Prerequisites**: [plan.md](plan.md), [spec.md](spec.md), [research.md](research.md), [data-model.md](data-model.md), [contracts/](contracts/), [quickstart.md](quickstart.md)

**Tests**: Required. The spec (SC-401–SC-410) and the constitution (principle VII: `TST-01`–`TST-05`) require unit, integration and architecture tests for every acceptance scenario, a two-copy test of 100 runs, 50 stop-in-the-middle tests, tenant-scope and log-scan tests and Domain + Application line coverage ≥ 80 %. Within each story, write the tests first and confirm they fail before implementing.

**Organization**: Tasks are grouped by user story so each story is its own verifiable increment. Story phases follow spec priority: US1, US2, US3 (P1); US4 (P2). The job engine (settings, lease, item loop, host, telemetry) and the single migration are built once in Foundational, because all three jobs share them and the plan calls for one additive migration (`AddBackgroundJobs`). US1 and US2 add the jobs on that engine; US3 proves the engine's guarantees (one run at a time, poison items, run retry, shutdown); US4 proves the operator's controls and visibility.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependency on an incomplete task)
- **[Story]**: The user story the task belongs to (US1–US4 from spec.md)
- Field constraints are cited as `data-model.md` `Entity.Field`; flows as data-model.md "State and flow" and "Item rules, by order state"; settings as `contracts/jobs-settings.md` and research R77; coordination as `contracts/job-coordination.md`; log and metric names as `contracts/job-telemetry.md`; discovery and handling as `contracts/order-settlement.md`. The cited document is canonical; tasks state only what they add.

## Path Conventions

> **Layout:** paths such as `src/...`, `tests/...` are relative to `backend/`. Paths starting with `docs/`, `specs/` or `README.md` are relative to the repository root (constitution v1.1.1).

Four Clean Architecture projects `src/Acme.Ticketing.{Domain,Application,Infrastructure,Api}/` and three test projects `tests/Acme.Ticketing.{UnitTests,IntegrationTests,ArchitectureTests}/`, unchanged (plan.md "Project Structure"). `Acme.Ticketing.UnitTests` references only Domain and Application, so tests of Infrastructure classes (lease store, work source, failure store, purger, hosted service) live in `Acme.Ticketing.IntegrationTests`, as plan.md lists them. The Domain project does not change.

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Confirm that no package is added and that the starting point is green.

- [X] T001 Confirm the baseline before any change: from `backend/` run `dotnet restore --locked-mode`, `dotnet format --verify-no-changes`, `dotnet build -c Release` (0 warnings) and `dotnet test -c Release --filter "Category!=Performance"`; note the test counts (459 unit, 9 architecture, 943 integration) for the final report. No package or lock file changes in this feature (plan.md "Technical Context", `CB-08`)

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: The refactor of settlement out of `OrderService`, the `Jobs` settings, the job abstractions, the two tables with their migration, the lease, failure and work-source stores, the tenant scope factory, the item loop, the hosted service, telemetry and the test helpers that every story uses.

**⚠️ CRITICAL**: No user story work can begin until this phase is complete.

### Refactor first: settlement moves out of `OrderService` (R71)

- [X] T002 Extract the resolution code (`ResolvePendingPaymentAsync`, `Apply`, `SendReversalAsync` and their private helpers) from `src/Acme.Ticketing.Application/Orders/OrderService.cs` into `src/Acme.Ticketing.Application/Orders/OrderSettlement.cs` behind `IOrderSettlement` in `src/Acme.Ticketing.Application/Orders/IOrderSettlement.cs`, a mechanical move with no behaviour change; `ResolvePendingPaymentAsync(orderId, attendeeId, ct)` returns `SettlementResult` (`Changed`, `NothingToDo`, `ProviderUnreachable`, data-model.md "Job abstractions"); make `OrderService` and `src/Acme.Ticketing.Application/Orders/OrderAdminService.cs` call `IOrderSettlement`; register it in `src/Acme.Ticketing.Application/DependencyInjection.cs`. Run the whole 004 test suite and confirm it passes untouched before any job exists (plan.md "Refactor first, jobs second")
- [X] T003 [P] Move or copy the 004 resolution unit tests into `tests/Acme.Ticketing.UnitTests/Application/Orders/OrderSettlementTests.cs` with assertions unchanged, and add the `SettlementResult` mapping cases (a change → `Changed`; a payment still unresolved with nothing to apply → `NothingToDo`; provider unreachable → `ProviderUnreachable`), per R71

### Tests for the foundation ⚠️ write first, confirm they fail

- [X] T004 [P] Write `JobBackoffTests` in `tests/Acme.Ticketing.UnitTests/Application/Jobs/JobBackoffTests.cs`: item backoff `min(cap, base × 2^(n−1))` gives 60, 120, 240, 480, 960, 1920, 3600, 3600 for base 60 and cap 3600; no overflow for large n; run retry waits `RunRetryBaseSeconds × 2^(k−1)` capped at 60 s (2, 4, 8 … 60), per `contracts/job-coordination.md` and research R72, R73
- [X] T005 [P] Write `JobsOptionsValidatorTests` in `tests/Acme.Ticketing.UnitTests/Application/Jobs/JobsOptionsValidatorTests.cs`: defaults are valid; every row of research R77 fails just outside its range (low and high) with a message that names the full key (for example `Jobs:OrderExpiry:IntervalSeconds must be between 5 and 86400.`); `Jobs:ItemBackoffMaxSeconds` below base fails naming both keys; the three per-job `Enabled` flags and the master `Jobs:Enabled` bind, per `contracts/jobs-settings.md`
- [X] T006 [P] Write `ItemJobTests` in `tests/Acme.Ticketing.UnitTests/Application/Jobs/ItemJobTests.cs` with NSubstitute stores and a fake handler: `Changed` → changed and failure row cleared; `NothingToDo` → skipped and cleared; `ProviderUnreachable` → skipped, no failure row; `ConflictException` with `IsConcurrentChange` → skipped, no failure row; any other exception → failed, failure recorded, the other items still run; a throw from discovery, lease renewal or result recording fails the run; a cancelled token between items stops the run as `Aborted` with no new item started; `OperationCanceledException` while cancelled is aborted, not failed; an alert is logged exactly when the item's count reaches `ItemFailuresBeforeAlert` and at each further multiple; every item runs through `ITenantScopeFactory` with the item's tenant and the run's correlation ID (data-model.md "Per item", research R70)
- [X] T007 [P] Write `JobMigrationTests` in `tests/Acme.Ticketing.IntegrationTests/Jobs/JobMigrationTests.cs`: migrate to `AddOrdersAndPayments` (or the latest 004 migration), insert orders and idempotency rows, apply `AddBackgroundJobs`, assert every existing row keeps every value; assert by name `ux_job_leases_name`, the unique index `(tenant_id, job_name, item_id)`, `ck_job_leases_last_result_values`, the FK `job_item_failures.tenant_id` → `organizers` with `RESTRICT`, the check constraints for `JobLease.ConsecutiveFailures` and `JobItemFailure.ConsecutiveFailures`, and the two partial indexes `ix_orders_hold_expires_at_awaiting` and `ix_payments_in_flight` with their predicates; `JobItemFailure.ItemId` has no FK (data-model.md "Tables", `DAT-03`, `DAT-05`)
- [X] T008 [P] Write `JobLeaseStoreTests` in `tests/Acme.Ticketing.IntegrationTests/Jobs/JobLeaseStoreTests.cs` against PostgreSQL: first acquire creates the row, due now → `Acquired`; a second holder immediately after → `Held(until)`; the same holder after release before `next_due_at` → `NotDue(at)`; a lapsed lease is taken over by another holder; `RenewAsync` extends only for the holder and returns false after a takeover; `ReleaseAsync` by a non-holder changes nothing; release sets `last_result`, `next_due_at` and `consecutive_failures` (0 on `success` and `aborted`, +1 on `failed`); two stores racing for one due job over 50 rounds give exactly one `Acquired` each round; times come from the database clock, per `contracts/job-coordination.md` and R69
- [X] T009 [P] Write `JobItemFailureStoreTests` in `tests/Acme.Ticketing.IntegrationTests/Jobs/JobItemFailureStoreTests.cs`: first failure creates a row with count 1 and `next_attempt_at` one base wait ahead; repeats raise the count and double the wait up to the cap; `JobItemFailure.LastError` keeps only the exception type name and is cut to its limit; `ClearAsync` deletes; `DeleteStaleAsync` deletes only rows not updated for 7 days; the row carries the order's tenant and one tenant's failure never touches another's (data-model.md "JobItemFailure", R72)
- [X] T010 [P] Write `JobWorkSourceTests` in `tests/Acme.Ticketing.IntegrationTests/Jobs/JobWorkSourceTests.cs`: expiry discovery returns only awaiting, not-deleted orders past `hold_expires_at − skew` with grace null or past, and no `charge` attempt in flight; settlement discovery returns orders with an `unknown` attempt or a `pending` one older than `Orders:StalePaymentSeconds`, in any order status, and nothing else; items whose `next_attempt_at` is in the future are left out; order is no failure row first, then oldest, then ID; the batch size caps the list; orders of two organizers are both found and only `(TenantId, ItemId)` is projected; a soft-deleted order is never returned, per `contracts/order-settlement.md` "Discovery" and R72

### Implementation for the foundation

- [X] T011 Add the options in `src/Acme.Ticketing.Application/Jobs/JobsOptions.cs` and `src/Acme.Ticketing.Application/Jobs/JobOptions.cs` (section `Jobs` with the per-job subsections `OrderExpiry`, `PaymentSettlement`, `IdempotencyPurge`) with the defaults and ranges of research R77, a validator that names the full key on every failure, and `ValidateOnStart()` registration in `src/Acme.Ticketing.Application/DependencyInjection.cs`; add the `Jobs` defaults to `src/Acme.Ticketing.Api/appsettings.json` (none is a secret, `SEC-04`); makes T005 pass
- [X] T012 [P] Add the cross-setting rule `Jobs:LeaseSeconds` > 2 × `Payments:TimeoutSeconds` + 10 to `src/Acme.Ticketing.Api/Options/TimeoutOrderValidator.cs` (or a sibling validator for `JobsOptions` in the same folder), with the message of `contracts/jobs-settings.md` naming both keys and the required minimum, plus a unit test of the rule (equal fails, one above passes) in the existing validator tests (R77, `CB-04`)
- [X] T013 [P] Add the job abstractions in `src/Acme.Ticketing.Application/Jobs/`: `IBackgroundJob.cs`, `JobRun.cs`, `JobRunResult.cs`, `JobDefinition.cs` per data-model.md "Job abstractions"; the store interfaces `IJobLeaseStore.cs` (`TryAcquireAsync` → `Acquired` · `NotDue(at)` · `Held(until)`, `RenewAsync`, `ReleaseAsync`), `IJobWorkSource.cs`, `IJobItemFailureStore.cs`, `IIdempotencyPurger.cs`, `ITenantScopeFactory.cs`; and `src/Acme.Ticketing.Application/Abstractions/ICorrelationContextWriter.cs` (`Use(string)`). No reference to hosting or the database (constitution I)
- [X] T014 [P] Implement the pure `JobBackoff` functions in `src/Acme.Ticketing.Application/Jobs/JobBackoff.cs` (item backoff and run retry wait, overflow-safe); makes T004 pass
- [X] T015 [P] Implement `JobTelemetry` in `src/Acme.Ticketing.Application/Jobs/JobTelemetry.cs`: the `Meter` `Acme.Ticketing.Jobs` with counters `jobs.runs` (`job`, `result`) and `jobs.items` (`job`, `outcome`), histogram `jobs.run.duration` (seconds) and observable gauges `jobs.last_run_timestamp` and `jobs.consecutive_failures`, with `job` as the only tag besides `result` and `outcome` (`contracts/job-telemetry.md`, R78); add `.AddMeter("Acme.Ticketing.Jobs")` in `src/Acme.Ticketing.Api/Observability/OpenTelemetrySetup.cs`
- [X] T016 [P] Add the entities `src/Acme.Ticketing.Infrastructure/Jobs/JobLease.cs` and `src/Acme.Ticketing.Infrastructure/Jobs/JobItemFailure.cs` (derive from `Entity`; `JobItemFailure` is `ITenantOwned`; `JobLease` is not), with configurations in `src/Acme.Ticketing.Infrastructure/Persistence/Configurations/JobLeaseConfiguration.cs` and `JobItemFailureConfiguration.cs` citing data-model.md `JobLease.Name`, `JobLease.HolderId`, `JobLease.LeaseExpiresAt`, `JobLease.NextDueAt`, `JobLease.LastResult`, `JobLease.ConsecutiveFailures`, `JobItemFailure.TenantId`, `JobItemFailure.JobName`, `JobItemFailure.ItemId`, `JobItemFailure.ConsecutiveFailures`, `JobItemFailure.LastError` (lengths, nullability, check constraints, unique indexes, FK `RESTRICT`); add the `DbSet`s to `src/Acme.Ticketing.Infrastructure/Persistence/TicketingDbContext.cs`
- [X] T017 [P] Add the two partial indexes `ix_orders_hold_expires_at_awaiting` and `ix_payments_in_flight` to `src/Acme.Ticketing.Infrastructure/Persistence/Configurations/OrderConfiguration.cs` and `OrderPartsConfiguration.cs` with the definitions of data-model.md "Indexes added to existing tables"
- [X] T018 Generate the additive migration `AddBackgroundJobs` with `dotnet ef migrations add AddBackgroundJobs --project src/Acme.Ticketing.Infrastructure --startup-project src/Acme.Ticketing.Api --output-dir Persistence/Migrations`, review that it creates only the two tables and two indexes, run `dotnet ef migrations has-pending-model-changes` (must report none), and confirm no lock file changed; makes T007 pass (depends on T016, T017)
- [X] T019 Implement `EfJobLeaseStore` in `src/Acme.Ticketing.Infrastructure/Jobs/EfJobLeaseStore.cs`: the atomic `INSERT … ON CONFLICT (name) DO UPDATE … WHERE (lease_expires_at <= now() OR holder_id = @me) AND next_due_at <= now()` of R69 writing the `Entity` columns and the `system` actor itself, renew, and release with the rules of `contracts/job-coordination.md`; makes T008 pass (depends on T016, T018)
- [X] T020 [P] Implement `EfJobItemFailureStore` in `src/Acme.Ticketing.Infrastructure/Jobs/EfJobItemFailureStore.cs`: raw upsert with `ON CONFLICT`, naming `tenant_id` explicitly, backoff from `JobBackoff` and the options, `ClearAsync`, `DeleteStaleAsync`; stores the exception type name only; makes T009 pass (depends on T016, T018)
- [X] T021 [P] Implement `EfJobWorkSource` in `src/Acme.Ticketing.Infrastructure/Jobs/EfJobWorkSource.cs`: LINQ discovery that ignores only the named `Tenant` filter (`IgnoreQueryFilters([TicketingDbContext.TenantFilter])`), keeps the soft-delete filter, selects `(TenantId, ItemId)` only, left-joins `job_item_failures`, applies the order and limit of R72; makes T010 pass (depends on T016, T018)
- [X] T022 [P] Implement `TenantScopeFactory` in `src/Acme.Ticketing.Infrastructure/Jobs/TenantScopeFactory.cs`: new scope from the root provider, `TenantContext.Use(tenantId)` first, `ICorrelationContextWriter.Use(correlationId)`, run the work, dispose the scope; `CurrentUser` stays unset (= `system`); and make `src/Acme.Ticketing.Api/Middleware/CorrelationContext.cs` also implement `ICorrelationContextWriter`, registered with it in `src/Acme.Ticketing.Api/DependencyInjection.cs` (R80)
- [X] T023 Implement the abstract `ItemJob` in `src/Acme.Ticketing.Application/Jobs/ItemJob.cs`: discover, then per item stop if cancelled, renew the lease (lost lease → stop as aborted), run the handler in `ITenantScopeFactory`, classify once (`SettlementResult`, `ConflictException` with `IsConcurrentChange`, cancellation while stopping, any other exception) and record the result through `IJobItemFailureStore`; log `JobItemFailed`, `JobItemSkipped` and the `ALERT job-item-failing` event 5002 with job, `OrderId`, `TenantId`, count and exception type only; source-generated `ILogger` messages (`OBS-01`); makes T006 pass (depends on T013–T015, T020, T021, T022)
- [X] T024 Implement `JobHostedService` in `src/Acme.Ticketing.Infrastructure/Jobs/JobHostedService.cs` and `JobsServiceCollectionExtensions.AddJobs()` in `src/Acme.Ticketing.Infrastructure/Jobs/JobsServiceCollectionExtensions.cs`: one `BackgroundService` per enabled job; await `ApplicationStarted` first (FR-419); acquire, or sleep until `NotDue`/`Held` time (≤ interval, small jitter); run in a new DI scope with a run correlation ID (UUID v7, `N` format) in the log scope with `Job`; run retry with `RunRetryLimit` and `JobBackoff` while keeping the lease; release with `next_due_at = now() + interval`; on shutdown release with `aborted` and `next_due_at = now()` under its own 5-second token; log `JobRunStarted`, `JobRunCompleted`, `JobRunFailed`, `JobLeaseLost`; update `JobTelemetry` and the `ALERT job-run-failing` event 5001 at `RunFailuresBeforeAlert`; register nothing when `Jobs:Enabled=false`, skip and log `JobDisabled` once for a job whose `Enabled` is false; call `AddJobs()` from `src/Acme.Ticketing.Infrastructure/DependencyInjection.cs`; do the `ApiFactory` `Jobs:Enabled=false` change of T026 first, so the existing integration tests never start jobs (R68, R73, R74, R78; depends on T019, T023)
- [X] T025 [P] Add the rule to `tests/Acme.Ticketing.ArchitectureTests/LayerDependencyTests.cs`: Application's `Jobs` namespace does not reference `Microsoft.Extensions.Hosting`, and hosted services exist only in Infrastructure (`TST-05`, R81)
- [X] T026 Update `tests/Acme.Ticketing.IntegrationTests/Infrastructure/ApiFactory.cs` so the shared host sets `Jobs:Enabled=false`, and add a `JobsApiFactory` plus helpers in `tests/Acme.Ticketing.IntegrationTests/Jobs/JobTestSupport.cs`: create orders and payment attempts in each state directly through the repositories, drive a job directly with a `FakeTimeProvider`, wait on the lease row or a log sink instead of `Task.Delay`, and capture log output and metrics; confirm the 943 existing integration tests still pass (R81, plan.md "Technical Context")

**Checkpoint**: The 004 tests pass on the extracted settlement, the migration applies, the lease, failure and work-source stores pass against PostgreSQL, and `JobHostedService` can run an item job. No job exists yet.

---

## Phase 3: User Story 1 - Orders settle without anyone opening them (Priority: P1) 🎯 MVP

**Goal**: An unpaid order past its hold is recorded as `expired`, a payment or refund with an unknown outcome is settled with the provider, and a late charge is reversed, all without any request about the order.

**Independent Test**: Create orders in each state (unpaid past hold, payment unknown inside grace and confirmed, payment unknown and unconfirmed, refund unknown, late charge), make no request about them, run the jobs, and check each order's status, tickets, audit records and the provider's charges and refunds (spec US1 "Independent Test").

### Tests for User Story 1 ⚠️ write first, confirm they fail

- [X] T027 [P] [US1] Write `ExpireOrdersJobTests` and `SettlePaymentsJobTests` in `tests/Acme.Ticketing.UnitTests/Application/Jobs/ExpireOrdersJobTests.cs` and `SettlePaymentsJobTests.cs`: the expiry job calls `IOrderSettlement.ExpireAsync(orderId, now − skew)` and nothing else; the settlement job calls `ResolvePendingPaymentAsync(orderId, null)` and nothing else; both discover through `IJobWorkSource` with the run's batch size and skew; neither holds an order rule (data-model.md "Item rules, by order state", FR-404)
- [X] T028 [P] [US1] Write `OrderSettlementExpireTests` in `tests/Acme.Ticketing.UnitTests/Application/Orders/OrderSettlementExpireTests.cs`: `ExpireAsync` locks the order, expires it when `ExpireIfDue` allows, saves once and returns `Changed`; an order already settled or not yet due returns `NothingToDo` and writes nothing; an order with a charge in flight is not expired (R71, FR-405)
- [X] T029 [P] [US1] Write `OrderExpiryJobTests` in `tests/Acme.Ticketing.IntegrationTests/Jobs/OrderExpiryJobTests.cs` against PostgreSQL with `FakeTimeProvider`: US1-1 an unpaid order past its hold becomes `expired` with an `order.expired` audit record by `system`, old and new status, the order's tenant, in the same save; its tickets stay available and availability, listings, payment and ticket counts are identical before and after (FR-406); an order one second before the hold end plus skew is not touched; an order with a charge in flight (`pending` or `unknown`) is not expired by this job; an order with grace still running is not expired; a backlog larger than the batch is cleared oldest first over several runs; an event deleted or a tenant disabled after the order was placed still has the order expired with the audit record in the order's own tenant; a second run changes nothing; after a simulated multi-day gap with 10 000 due orders every run handles at most `BatchSize` items and the end state equals that of runs on time; with the defaults (60 s interval, 5 s skew) an order is expired within 65 s of its hold end, inside the 120 s of SC-401 (FR-401, FR-406, FR-407, SC-401)
- [X] T030 [P] [US1] Write `PaymentSettlementJobTests` in `tests/Acme.Ticketing.IntegrationTests/Jobs/PaymentSettlementJobTests.cs` against PostgreSQL with the simulated gateway: US1-2 an `unknown` charge confirmed by the provider inside grace → `paid`, tickets issued, `order.paid` audit by `system`; US1-3 no charge found, or grace ended → attempt `failed` (`no charge`) and order `expired`; US1-4 a `paid` order with an `unknown` refund → completed, failed or restarted by the 004 rules with at most one refund asked of the provider; an `unknown` or stale `pending` reversal → completed, or retried or restarted as 004; a late charge on an expired order → `order.charge-reversed` and exactly one reversal sent; a fresh `pending` attempt (younger than `Orders:StalePaymentSeconds`) is not touched; US1-5 an order settled by a request just before the job reaches it is unchanged and the item counts as skipped, not failed; US1-6 provider unreachable → every order unchanged, none paid or expired because of it, skipped not failed, no failure row, and the next run with the provider back settles them; a provider lookup slower than `Payments:TimeoutSeconds` is cut off at its own limit, that item is skipped, and the other items of the run are still processed (FR-402, FR-403, FR-405, FR-416)
- [X] T031 [P] [US1] Write `SettlementParityTests` in `tests/Acme.Ticketing.IntegrationTests/Jobs/SettlementParityTests.cs`: run each scenario of T030 twice on identical data, once through `GET /api/v1/me/orders/{id}` (the request path) and once through the job, and compare status, tickets, audit records (action, actor except `system` vs request caller, old and new status) and the provider's recorded calls, which must be equal (SC-404, FR-404)
- [X] T032 [P] [US1] Write `JobTenantScopeTests` in `tests/Acme.Ticketing.IntegrationTests/Jobs/JobTenantScopeTests.cs` with two organizers: each change a job makes lands in its own tenant (order, tickets, audit record tenant); a failure in one organizer's order leaves the other's untouched; discovery selects no personal field (inspect the generated SQL or the projected type); the failure row carries the order's tenant (constitution II, FR-411, FR-407)

### Implementation for User Story 1

- [X] T033 [US1] Add `ExpireAsync(orderId, now, ct)` to `src/Acme.Ticketing.Application/Orders/OrderSettlement.cs` and `IOrderSettlement.cs`: take the order `FOR UPDATE` lock only (no event or ticket type lock, plan.md "Lock order"), call `Order.ExpireIfDue(now)`, save once through the existing audit interceptor, return `SettlementResult`; a `ConflictException` with `IsConcurrentChange` propagates for `ItemJob` to classify; no new order rule in Domain; makes T028 pass
- [X] T034 [P] [US1] Implement `ExpireOrdersJob` in `src/Acme.Ticketing.Application/Jobs/ExpireOrdersJob.cs`: `DiscoverAsync` → `IJobWorkSource.FindExpirableOrdersAsync(run.Now − skew, run.BatchSize)`, `HandleAsync` → `IOrderSettlement.ExpireAsync`; name `order-expiry`; makes T027 pass (depends on T023, T033)
- [X] T035 [P] [US1] Implement `SettlePaymentsJob` in `src/Acme.Ticketing.Application/Jobs/SettlePaymentsJob.cs`: `DiscoverAsync` → `IJobWorkSource.FindOrdersToSettleAsync(run.Now, StalePaymentSeconds, run.BatchSize)`, `HandleAsync` → `IOrderSettlement.ResolvePendingPaymentAsync(orderId, null)`; name `payment-settlement`; makes T027 pass (depends on T023)
- [X] T036 [US1] Register both jobs in `src/Acme.Ticketing.Application/DependencyInjection.cs` and add one `JobHostedService` each in `AddJobs()` (`src/Acme.Ticketing.Infrastructure/Jobs/JobsServiceCollectionExtensions.cs`) with the per-job interval and batch size; run T029–T032 and make them pass (depends on T034, T035, T024)

**Checkpoint**: Orders in every 004 state are settled with no request, the result equals the request path's, and tenants stay separate. MVP (with US2 for the privacy promise).

---

## Phase 4: User Story 2 - Used-up idempotency records are removed (Priority: P1)

**Goal**: Finished idempotency records past their retention are deleted in bounded batches, and records still in progress are never deleted.

**Independent Test**: Create records well past their end time, just past it, still valid and still being processed; run the job; exactly the finished, expired ones are gone and no request is affected (spec US2 "Independent Test").

### Tests for User Story 2 ⚠️ write first, confirm they fail

- [X] T037 [P] [US2] Write `PurgeIdempotencyJobTests` in `tests/Acme.Ticketing.UnitTests/Application/Jobs/PurgeIdempotencyJobTests.cs`: the job calls `IIdempotencyPurger.PurgeAsync(batchSize, now)`, then `IJobItemFailureStore.DeleteStaleAsync(now − 7 days)`, and returns the deleted counts as the run's changed count; it logs `IdempotencyPurged` with counts only (R76)
- [X] T038 [P] [US2] Write `IdempotencyPurgeJobTests` in `tests/Acme.Ticketing.IntegrationTests/Jobs/IdempotencyPurgeJobTests.cs` against PostgreSQL with `FakeTimeProvider`: US2-1 completed records whose `expires_at` has passed are deleted; US2-2 a completed record still within retention and an `in_progress` record whose lease has not been over for a full extra `Idempotency:LeaseSeconds` are kept; an `in_progress` record whose lease ended more than one full lease ago is deleted; US2-3 a repeated request with a purged key is processed as a new request; US2-4 with more expired records than `BatchSize` only `BatchSize` are deleted per run, in chunks of 500, clearing the backlog over several runs and checking cancellation between chunks; a row locked by a concurrent claim is skipped (`SKIP LOCKED`) and the purge does not wait for it; US2-5 one `IdempotencyPurged` line with the count and no log line, metric or audit record containing `response_body` content, buyer name or email; `job_item_failures` rows not updated for 7 days are deleted and newer ones kept; SC-405 no finished expired record remains after one purge interval (FR-408, FR-409, FR-410)

### Implementation for User Story 2

- [X] T039 [US2] Implement `EfIdempotencyPurger` in `src/Acme.Ticketing.Infrastructure/Jobs/EfIdempotencyPurger.cs`: raw `DELETE FROM idempotency_records WHERE id IN (SELECT id … WHERE <eligible> ORDER BY expires_at, id LIMIT 500 FOR UPDATE SKIP LOCKED)` per chunk with the eligibility of R76, each chunk its own short statement, token checked between chunks, stops at `BatchSize`, never selects `response_body`, uses the application `TimeProvider`; add it to `AddJobs()`; makes T038 purge cases pass
- [X] T040 [US2] Implement `PurgeIdempotencyJob` in `src/Acme.Ticketing.Application/Jobs/PurgeIdempotencyJob.cs` (name `idempotency-purge`, batch job, no tenant items) and register it with its `JobHostedService` (interval 900 s, batch 5000 by default) in `src/Acme.Ticketing.Application/DependencyInjection.cs` and `AddJobs()`; add the `IdempotencyPurged` message; makes T037 and T038 pass (depends on T039)
- [X] T041 [US2] Update the retention wording in `docs/adr/0017-idempotency-keys.md` and in the `contracts/idempotency.md` of feature 004 where it says the purge belongs to feature 005, to say that feature 005 now purges, with the eligibility rule of R76 (closes the open promise of 004 convergence task T133)

**Checkpoint**: Personal data in stored responses no longer outlives the retention period, and the purge never changes a request's outcome.

---

## Phase 5: User Story 3 - Jobs run safely, once, and stop cleanly (Priority: P1)

**Goal**: With several copies, a job runs once at a time; one failing item never stops the rest and never starves healthy ones; a failing run is retried and then reported; a stop in the middle of a run is clean and the next start completes the work.

**Independent Test**: Start two copies against one database and check each job's work is done once; make one item fail and check the others complete; stop the service mid-run and check it exits within the shutdown time and the next start finishes what was left (spec US3 "Independent Test").

### Tests for User Story 3 ⚠️ write first, confirm they fail

- [X] T042 [P] [US3] Write `TwoCopiesTests` in `tests/Acme.Ticketing.IntegrationTests/Jobs/TwoCopiesTests.cs`: two hosts with jobs on over one database and one provider, 100 runs over orders needing expiry, a late-charge reversal and a refund with unknown outcome; each order has at most one `order.expired` audit record, one refund and one reversal asked of the provider; for each job only one copy completes a run per interval; when the holding copy is stopped, the other takes over no later than `Jobs:LeaseSeconds` after its last renew, and at once after a graceful stop (US3-1, SC-403, FR-412)
- [X] T043 [P] [US3] Write `PoisonItemTests` in `tests/Acme.Ticketing.IntegrationTests/Jobs/PoisonItemTests.cs`: one order whose handling always throws among 100 healthy ones → the 99 others are processed and the failure is logged with order and tenant IDs (US3-2); the failure row goes to counts 1, 2, 3 … with waits 60, 120, 240 … up to the cap; after 10 failures in a row and a batch size of 1 a healthy item that becomes due is still processed in the same run ahead of the poison item; at the 5th failure `ALERT job-item-failing` (event 5002) is logged with identifiers only, and again at the 10th; the item stays eligible and is settled as soon as its cause clears, after which its failure row is gone (SC-408, FR-414)
- [X] T044 [P] [US3] Write `RunRetryTests` in `tests/Acme.Ticketing.IntegrationTests/Jobs/RunRetryTests.cs`: discovery throws (database unreachable simulated by a failing work source) → the run is retried `RunRetryLimit` times with growing waits while keeping the lease, then logged as failed, `consecutive_failures` incremented and the next run left to the next due time; `RunRetryLimit = 0` means one attempt; a run that ends normally resets the count; at `RunFailuresBeforeAlert` runs in a row `ALERT job-run-failing` (event 5001) is logged; a failing job never stops the service or another job; a job that takes longer than its interval does not overlap itself and starts at the next due time after it ends (US3-3, FR-413, FR-415)
- [X] T045 [P] [US3] Write `ShutdownTests` in `tests/Acme.Ticketing.IntegrationTests/Jobs/ShutdownTests.cs`: 50 iterations that stop the host in the middle of a settlement run (slow simulated provider, several orders in flight); the host stops within `HostOptions.ShutdownTimeout`, no new item starts after the stop begins, the log has `JobRunCompleted … aborted=true`, `job_leases.last_result = aborted` with `next_due_at` at now, no order is left half applied (every order is in its old or its new state, an interrupted charge or refund is a stale `pending` attempt), and the next start settles the remaining orders with the same result as an uninterrupted run (US3-4, US3-5, SC-407, FR-417)
- [X] T046 [P] [US3] Write `JobLogScanTests` in `tests/Acme.Ticketing.IntegrationTests/Jobs/JobLogScanTests.cs`: run every job over orders carrying a distinctive buyer name, buyer email, payment token and stored response body, including a failing item and a provider fault, then scan all captured log output, all metric tags and every audit record written by the jobs: 0 hits; every line of a run carries the same `CorrelationId` and the `Job` property, and that ID equals the `correlation_id` of the audit records the run wrote; `JobRunCompleted` names the job, found, changed, skipped, failed and the duration (US3-6, FR-410, FR-418, SC-409, `OBS-02`)

### Implementation for User Story 3

- [X] T047 [US3] Fix whatever T042–T046 reveal in `src/Acme.Ticketing.Application/Jobs/ItemJob.cs`, `src/Acme.Ticketing.Infrastructure/Jobs/JobHostedService.cs`, `EfJobLeaseStore.cs`, `EfJobItemFailureStore.cs` and `EfJobWorkSource.cs` until all five test classes pass, without changing any order rule; in particular confirm the lease renewal after every item, release under its own 5-second token, the order "no failure row first" for a batch of 1, and that discovery and recording failures are run failures while item exceptions are not (contracts/job-coordination.md, R72–R74)
- [X] T048 [US3] Check cancellation end to end: every async call in the jobs and stores forwards its `CancellationToken` and CA2016 stays an error; add the missing token forwarding found by the build or by T045; confirm that no transaction is open during a provider call, as in 004 (`OBS-06`, plan.md "Performance Goals")

**Checkpoint**: Jobs are single-run, fault-isolated, retried, alertable and stop cleanly; the next start finishes the work.

---

## Phase 6: User Story 4 - The operator controls and sees the jobs (Priority: P2)

**Goal**: An operator can switch each job off, change its interval and batch size, sees invalid values refused at start, and can read from logs and metrics when each job last ran, how long it took and whether it failed, while readiness stays untouched.

**Independent Test**: Start the service with different settings (interval, batch size, a job disabled, an invalid value) and check each takes effect, a disabled job never runs, and an invalid value stops the start with a clear message (spec US4 "Independent Test").

### Tests for User Story 4 ⚠️ write first, confirm they fail

- [X] T049 [P] [US4] Write `JobSettingsTests` in `tests/Acme.Ticketing.IntegrationTests/Jobs/JobSettingsTests.cs`: US4-1 `Jobs:PaymentSettlement:Enabled=false` → that job never runs (no lease row, no `jobs.runs` for it), the other two do, and one `JobDisabled` line is logged at start; `Jobs:Enabled=false` → no job loop, no job log line other than the one "Background jobs are off in this instance" line, and the API serves requests (FR-419); US4-2 each invalid value of `contracts/jobs-settings.md` (`Jobs:OrderExpiry:IntervalSeconds=1`, `Jobs:ItemBackoffMaxSeconds` below base, `Jobs:LeaseSeconds=20`) stops the start naming the full key; an interval and a batch size are honoured (`jobs.items{outcome=found}` ≤ batch size, `next_due_at` = end + interval); no run starts before `DatabaseInitializerHostedService` has finished (FR-419, FR-420)
- [X] T050 [P] [US4] Write `JobReadinessTests` in `tests/Acme.Ticketing.IntegrationTests/Jobs/JobReadinessTests.cs`: with a job that fails on every run and with a job switched off, `/health/ready` answers 200 and `/health/live` answers 200; no health check for jobs is registered (US4-5, FR-423, R79)
- [X] T051 [P] [US4] Write `JobTelemetryTests` in `tests/Acme.Ticketing.IntegrationTests/Jobs/JobTelemetryTests.cs` with a `MeterListener`: after runs, `jobs.runs` (`success`, `failed`, `aborted`), `jobs.items` (`found`, `changed`, `skipped`, `failed`), `jobs.run.duration`, `jobs.last_run_timestamp` and `jobs.consecutive_failures` report the right values; the only tags are `job`, `result` and `outcome` (never tenant, order or user); US4-3 the `JobRunCompleted` log gives the last run time, duration and counts, and US4-4 `ALERT job-run-failing` appears at the configured count of failed runs in a row (FR-421, FR-422, SC-410, `contracts/job-telemetry.md`)

### Implementation for User Story 4

- [X] T052 [US4] Fix whatever T049–T051 reveal in `src/Acme.Ticketing.Infrastructure/Jobs/JobsServiceCollectionExtensions.cs`, `JobHostedService.cs`, `src/Acme.Ticketing.Application/Jobs/JobTelemetry.cs` and `JobsOptions.cs` until they pass; confirm that the "off in this instance" line, the per-job `JobDisabled` line and the observable gauge reading of `consecutive_failures` from the lease row are in place; no change to the health checks (R77–R79)

**Checkpoint**: All four stories work independently; an operator can run and observe the jobs from settings, logs and metrics alone.

---

## Phase 7: Polish & Cross-Cutting Concerns

**Purpose**: Performance proof, documentation, the compliance report and the full gates.

- [X] T053 [P] Write `JobsPerformanceTests` in `tests/Acme.Ticketing.IntegrationTests/Performance/JobsPerformanceTests.cs` (`Category=Performance`, local only): with 100 000 expired idempotency records and 10 000 expired orders waiting, request p95 stays within 10 % of the baseline while the jobs clear the backlog (SC-406)
- [X] T054 [P] Write the ADRs `docs/adr/0020-in-process-jobs-with-database-lease.md` (research R68, R69, R74: one hosted service per job, lease and schedule row, database clock for leases) and `docs/adr/0021-shared-settlement-and-item-backoff.md` (R71, R72, R75: one settlement code path, poison-item backoff, `TimeProvider` with skew tolerance), each with context, decision, alternatives and consequences, and add them to the ADR index if one exists
- [X] T055 [P] Write `docs/operations/jobs.md`: the settings table of research R77, how to switch a job or a copy off (`Jobs__Enabled=false`, `Jobs__<Job>__Enabled=false`), the log events, the two `ALERT` events and the metrics of `contracts/job-telemetry.md`, the lease row query of quickstart section 5, what a stuck order looks like and how to find it, and the `OPS-03` note that alerts are set up later from these inputs
- [X] T056 [P] Update `README.md` (Jobs settings table with defaults, project structure, test commands for `FullyQualifiedName~Jobs`) and `docs/architecture.md` (Jobs section with the run and lease diagram of data-model.md "Run lifecycle", the `IJobWorkSource` queue seam and the `IJobLeaseStore` cache seam for Phase 2)
- [X] T057 Update `docs/compliance-report.md`: `INT-01` → Pass with implementing files and covering tests; add evidence for `OBS-01`, `OBS-02`, `OBS-04`, `OBS-05`, `OBS-06`, `SEC-05`, `SEC-06`, `SEC-07`, `DAT-03`, `DAT-05`, `API-10`, `TST-01`, `TST-02`, `TST-03`, `TST-05`, `CB-04`, `DEL-05` and `OPS-04`; record the final test counts and coverage; keep the entries for deferred items unchanged (`OPS-04`)
- [X] T058 Run the full gates from `backend/`: `dotnet restore --locked-mode` (no lock file diff), `dotnet format --verify-no-changes`, `dotnet build -c Release` (0 warnings), `dotnet test -c Release --filter "Category!=Performance" --collect:"XPlat Code Coverage" --results-directory TestResults`, then the `reportgenerator` gate (Domain + Application ≥ 80 % lines); fix any failure and record the counts in the compliance report
- [X] T059 Walk through [quickstart.md](quickstart.md) sections 1–8 by hand with the short-time settings, record the result of each section in `docs/compliance-report.md`, and tick this task only when every expected result is seen (section 6 is covered by `PoisonItemTests`)

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: none.
- **Foundational (Phase 2)**: depends on Setup; blocks every story. Inside it: T002 → T003 first (refactor with the 004 tests green); tests T004–T010 before their implementation; T011 before T012; T016 and T017 → T018 → T019–T021; T013–T015 and T022 before T023; the `ApiFactory` switch of T026 and T019 and T023 before T024; the rest of T026 before any integration test of a story.
- **User Story 1 (Phase 3)**: depends on Foundational. It adds `ExpireAsync` and the two item jobs.
- **User Story 2 (Phase 4)**: depends on Foundational only; independent of US1 (different job, different table). Can run in parallel with US1.
- **User Story 3 (Phase 5)**: depends on Foundational and on US1 (its tests drive the expiry and settlement jobs); T045 and T043 need a working settlement job.
- **User Story 4 (Phase 6)**: depends on Foundational; T049 and T051 are most meaningful after US1 and US2 give the hosts real jobs.
- **Polish (Phase 7)**: depends on all stories. T058 and T059 come last.

### Within each story

- Tests first and failing, then implementation.
- Application interfaces before Infrastructure stores; stores before `ItemJob`; `ItemJob` before the concrete jobs; jobs before hosted-service registration.

### Parallel Opportunities

- Foundational tests T004–T010 touch different files and can be written together; implementation tasks marked [P] (T012–T017, T020–T022, T025) touch different files.
- US1 tests T027–T032 are all [P]; T034 and T035 are [P].
- US2 and US1 can be built in parallel by different people after Foundational.
- US3 tests T042–T046 are all [P]; US4 tests T049–T051 are all [P].
- Polish tasks T053–T056 are [P].

---

## Parallel Example: Foundational stores

```bash
# After T018 (migration) these three stores are independent files:
Task: "Implement EfJobLeaseStore in src/Acme.Ticketing.Infrastructure/Jobs/EfJobLeaseStore.cs"
Task: "Implement EfJobItemFailureStore in src/Acme.Ticketing.Infrastructure/Jobs/EfJobItemFailureStore.cs"
Task: "Implement EfJobWorkSource in src/Acme.Ticketing.Infrastructure/Jobs/EfJobWorkSource.cs"
```

## Parallel Example: User Story 1

```bash
# Tests together:
Task: "ExpireOrdersJobTests / SettlePaymentsJobTests in tests/Acme.Ticketing.UnitTests/Application/Jobs/"
Task: "OrderExpiryJobTests in tests/Acme.Ticketing.IntegrationTests/Jobs/OrderExpiryJobTests.cs"
Task: "PaymentSettlementJobTests in tests/Acme.Ticketing.IntegrationTests/Jobs/PaymentSettlementJobTests.cs"
Task: "SettlementParityTests in tests/Acme.Ticketing.IntegrationTests/Jobs/SettlementParityTests.cs"

# Jobs together, once ExpireAsync (T033) exists:
Task: "ExpireOrdersJob in src/Acme.Ticketing.Application/Jobs/ExpireOrdersJob.cs"
Task: "SettlePaymentsJob in src/Acme.Ticketing.Application/Jobs/SettlePaymentsJob.cs"
```

---

## Implementation Strategy

### MVP first (User Story 1, with User Story 2)

1. Phase 1, then Phase 2 (the refactor first, with the 004 suite green before any job exists).
2. Phase 3 (US1): orders settle without a request. Stop and validate with quickstart sections 1–3.
3. Phase 4 (US2): the purge keeps the 004 privacy promise. US1 and US2 are both P1 and together are the minimum release.

### Incremental delivery

1. Foundation → engine ready, no job.
2. US1 → expiry and settlement. US2 → purge.
3. US3 → proof of single-run, poison handling, retry, shutdown (may fix engine defects found by the tests).
4. US4 → operator proof (settings, readiness, telemetry).
5. Polish → performance, docs, compliance report, full gates, quickstart.

### Commit guidance (CLAUDE.md "Commit messages")

Commit by size, not by step: one commit for `tasks.md` itself; then the implementation in meaningful units (for example Foundational with its refactor; US1 and US2; US3 and US4 with Polish), each with its code, tests, docs and `[X]` ticks.

---

## Notes

- [P] tasks = different files, no dependency on an incomplete task.
- [Story] labels map tasks to user stories; Setup, Foundational and Polish tasks have none.
- No job may contain an order rule (FR-404): if a test needs one, the rule belongs in `Order` or `OrderSettlement`.
- Spec wording flagged in plan.md (the clock for order times, R75; ID-only cross-tenant discovery, Complexity Tracking) was amended in spec.md (edge case and FR-411) and is implemented as planned.
- Avoid: `Task.Delay` in tests (wait on the lease row or a log sink), cross-story dependencies other than the ones listed above, and tag or log fields that hold tenant, order, buyer or token data in metrics.
