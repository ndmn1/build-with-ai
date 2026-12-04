# Data Model: Background Workers

**Feature**: 005-background-workers | **Spec**: [spec.md](spec.md) | **Research**: [research.md](research.md)

The feature adds no field to any order table and no API shape. It adds two small system tables, three
indexes, the job abstractions and the `Jobs` settings. One additive migration, `AddBackgroundJobs`.

## Tables

### JobLease — table `job_leases`

One row per job name. Created by the first acquire (`INSERT … ON CONFLICT`), never deleted.
Infrastructure only (like `IdempotencyRecord`): not a domain concept, never exposed by the API.
It derives from `Entity` (UUID v7, stamps, `version`), and its raw statements write those columns
themselves with the `system` actor (constitution IV).

| Column | Type | Rules |
|---|---|---|
| `Name` | text(50) | unique (`ux_job_leases_name`); `order-expiry`, `payment-settlement`, `idempotency-purge` |
| `HolderId` | text(100)? | the copy that holds the job: host name + process ID + a start GUID. Null when released |
| `LeaseExpiresAt` | timestamptz | holder lost after this; renewed after every item |
| `NextDueAt` | timestamptz | the job is not started before this |
| `LastStartedAt`, `LastFinishedAt` | timestamptz? | of the last run |
| `LastResult` | text(10)? | `success` · `failed` · `aborted` (shutdown) |
| `ConsecutiveFailures` | int | failed runs in a row; reset by a run that ends normally; ≥ 0 |

Not `ITenantOwned`: the lease is global. Check constraint `ck_job_leases_last_result_values`.

### JobItemFailure — table `job_item_failures`

One row per item that failed on its last visit (research R72). Deleted when the item succeeds or is
found already settled.

| Column | Type | Rules |
|---|---|---|
| `TenantId` | uuid | FK `organizers` (`RESTRICT`); the `Tenant` named filter applies (`ITenantOwned`) |
| `JobName` | text(50) | |
| `ItemId` | uuid | the order ID. No FK, so an order removal can never be blocked by plumbing |
| `ConsecutiveFailures` | int | ≥ 1 |
| `NextAttemptAt` | timestamptz | not selected before this |
| `LastFailedAt` | timestamptz | |
| `LastError` | text(200) | the exception type name only (FR-410). Never a message, an order field or a payload |

Unique `(tenant_id, job_name, item_id)`. Raw upsert and delete name `tenant_id` explicitly (Complexity
Tracking). Rows not updated for 7 days are deleted by the purge job.

### Indexes added to existing tables

| Index | Table | Definition | Used by |
|---|---|---|---|
| `ix_orders_hold_expires_at_awaiting` | `orders` | `(hold_expires_at, id) WHERE status = 'awaiting_payment' AND is_deleted = false` | expiry job discovery |
| `ix_payments_in_flight` | `payments` | `(attempted_at, id) WHERE outcome IN ('pending','unknown')` | settlement job discovery |
| (existing) `ix_idempotency_records_expires_at` | `idempotency_records` | `(expires_at)` | purge job |

Both new ones are partial, so they stay small however many orders exist. The migration is additive and
backward compatible (`DAT-03`). It is not applied automatically in Production.

## Job abstractions (Application, namespace `Acme.Ticketing.Application.Jobs`)

| Type | Role |
|---|---|
| `IBackgroundJob` | `Name`; `RunAsync(JobRun run, CancellationToken)` → `JobRunResult` |
| `JobRun` | `RunId`, `CorrelationId`, `JobName`, `Now` (the run's start, from `TimeProvider`), `BatchSize`, `Skew` |
| `JobRunResult` | `Found`, `Changed`, `Skipped`, `Failed` (counts) and `Aborted` (stopped by shutdown) |
| `ItemJob` (abstract) | the loop of R70: discover → scope → handle → classify → record. Abstract members: `DiscoverAsync`, `HandleAsync` |
| `ExpireOrdersJob`, `SettlePaymentsJob` | the two item jobs. `HandleAsync` calls `IOrderSettlement` only |
| `PurgeIdempotencyJob` | batch job: `IIdempotencyPurger.PurgeAsync`, then stale failure rows |
| `JobDefinition` | name, type, `Enabled`, interval, batch size: what the host needs to schedule one job |
| `JobsOptions`, `JobOptions` | section `Jobs` and its three per-job subsections; validators (R77) |
| `JobBackoff` | pure functions: item backoff `min(cap, base × 2^(n−1))` and run retry wait |
| `JobTelemetry` | the `Meter` and the instruments of R78 |
| `IJobLeaseStore` | `TryAcquireAsync(name, holder)` → `Acquired` · `NotDue(at)` · `Held(until)`; `RenewAsync`; `ReleaseAsync(name, holder, result, nextDue)` |
| `IJobWorkSource` | `FindExpirableOrdersAsync(now, batch)`, `FindOrdersToSettleAsync(now, staleSeconds, batch)` → `IReadOnlyList<JobItem>` (`TenantId`, `ItemId`); applies the order of R72 |
| `IJobItemFailureStore` | `RecordFailureAsync(job, tenant, item, errorType)` → new count; `ClearAsync(job, tenant, item)`; `DeleteStaleAsync(olderThan)` |
| `IIdempotencyPurger` | `PurgeAsync(batchSize, now)` → deleted count |
| `ITenantScopeFactory` | `Task<T> RunAsync<T>(Guid tenantId, string correlationId, Func<IServiceProvider, Task<T>>)`: new scope, sets tenant and correlation, disposes the scope |
| `ICorrelationContextWriter` | `Use(string)`; implemented by the Api's `CorrelationContext` |
| `IOrderSettlement` | `ResolvePendingPaymentAsync(orderId, attendeeId, ct)` → `SettlementResult`; `ExpireAsync(orderId, now, ct)` → `SettlementResult` (moved from `OrderService`, R71) |

`SettlementResult` is `Changed`, `NothingToDo` or `ProviderUnreachable`. The job counts `Changed` as
changed, `NothingToDo` and `ProviderUnreachable` as skipped (the latter is logged at `Information`, not
as a failure).

### Infrastructure (namespace `Acme.Ticketing.Infrastructure.Jobs`)

`JobHostedService` (one per job), `EfJobLeaseStore`, `EfJobItemFailureStore`, `EfJobWorkSource`,
`EfIdempotencyPurger`, `TenantScopeFactory`, the two entities with their configurations, and
`JobsServiceCollectionExtensions.AddJobs()`, called from `AddInfrastructure()`. The job classes and
options are registered from `AddApplication()`.

## State and flow

### Run lifecycle

```text
 (start gate) ApplicationStarted
      │
      ▼
 TryAcquire ──NotDue(at)/Held(until)──► sleep until at/until (≤ interval, + small jitter) ──┐
      │ Acquired                                                                           │
      ▼                                                                                    │
 run ─ item errors → item failure rows (run goes on)                                       │
   │  discovery/renew/record throws → run failed → retry (limit, growing wait, lease kept) │
   │                                                                                       │
   ▼                                                                                       │
 Release(result, next_due = now() + interval) ◄── shutdown: result=aborted, next_due = now()
      │                                                                                    │
      └──────────────────────────────────────────────────────────────────────────────────┘
```

### Per item (item jobs)

```text
discover (≤ BatchSize, healthy first, oldest first, backoff ended)
   │ for each item, stop if shutdown
   ▼
renew lease → tenant scope (TenantContext.Use, correlation = run) → handler
   ├─ Changed ─────────► clear failure row · changed++
   ├─ NothingToDo ─────► clear failure row · skipped++      (settled by a request first: FR-405)
   ├─ ProviderUnreachable ► skipped++ (no failure row; found again next run: US1-6)
   ├─ ConflictException (concurrent change) ► skipped++ (no failure row)
   └─ any other exception ► log JobItemFailed · upsert failure row (count+1, backoff) · failed++
                            · count reaches threshold → ALERT job-item-failing
```

## Item rules, by order state

The job never contains these rules; they are in `Order` and `OrderSettlement` (R71). The table says which
job reaches the order and what the shared code does.

| Order state | Job | Shared code | Result |
|---|---|---|---|
| awaiting payment, hold ended, no charge in flight, grace null or ended | expiry | `ExpireAsync` → `Order.ExpireIfDue` | `expired`, `order.expired` by `system` in the same save; tickets already available |
| awaiting payment, charge `unknown` or stale `pending`, provider says charged, grace running | settlement | `Apply` → `CompletePayment` | `paid`, tickets issued |
| same, provider says no charge, or grace ended | settlement | `Apply` → `RejectPayment` then `ExpireIfDue` | attempt `failed` (`no charge`), order `expired` |
| expired, charge `unknown`, provider says charged | settlement | `Apply` → `ReverseLateCharge`, reversal sent at once | `order.charge-reversed`, one reversal |
| paid, refund `unknown` or stale `pending` | settlement | `Apply` → `CompleteRefund` / `FailRefund` / `MarkRefundNotFound` | refunded, or paid again, at most one refund asked of the provider |
| reversal `unknown` or stale `pending` | settlement | `Apply` → `CompleteReversal` / `FailReversal` + `RetryReversal` / `RestartRefund` | as 004 |
| any of the above, provider unreachable | settlement | no change | skipped, found next run |
| already settled by a request | either | lock, re-read, no change | skipped |

## Configuration

Section `Jobs`, keys, defaults and ranges: [research.md R77](research.md). Typed options in Application
(`JobsOptions`, validated with `ValidateOnStart`), cross-setting rule in the Api's `TimeoutOrderValidator`.
`appsettings.json` carries the defaults (none is a secret), the README table lists them, and
`ApiFactory` turns `Jobs:Enabled` off for the shared test host.

## Seed data

None. The development seeder is unchanged. The quickstart makes orders expire by lowering
`Orders:HoldMinutes` and the job interval instead.
