# Research: Background Workers

**Feature**: 005-background-workers | **Date**: 2026-12-05 | **Spec**: [spec.md](spec.md)

Decisions continue the numbering of 004 (R52–R67). Each has a decision, a rationale and the
alternatives considered. No `NEEDS CLARIFICATION` remains: the one clarification (poison items) is
resolved by R72.

## R68. Job engine: one hosted service per job, in-process (`INT-01`, `B01`, FR-413, FR-419)

- **Decision**: Each job is a class in Application behind `IBackgroundJob` (`Name`, `RunAsync`). One
  Infrastructure `BackgroundService` per job (`JobHostedService`, created by `AddJob<TJob>()`)
  owns that job's schedule. Per run it creates a DI scope, resolves the job, runs it, and releases
  the lease. A loop, not a `PeriodicTimer`, so a run that takes longer than the interval never
  overlaps itself: the next due time is measured from the end of the run (FR-413).
- **Start gate**: the loop first awaits `IHostApplicationLifetime.ApplicationStarted`. That fires
  after every `IHostedService.StartAsync` has finished, including `DatabaseInitializerHostedService`
  (migrations, seeding), so no run starts before the start-up checks (FR-419). Options are
  validated with `ValidateOnStart()` before any hosted service starts.
- **API-only copies**: `Jobs:Enabled=false` registers no job loop at all. Per-job `Enabled=false`
  skips that loop and logs once at start that the job is off (US4-1).
- **Rationale**: The constitution fixes an in-process hosted worker (`B01`). A loop per job isolates
  failures (a failing job never stops another or the service, FR-415) and keeps each schedule
  independent.
- **Alternatives**: One service running all jobs in sequence (a slow job delays the others, a crash
  affects all). Quartz or Hangfire (`B01`'s other options; new dependency and tables for three jobs,
  and not the chosen answer). `PeriodicTimer` (ticks at fixed times, so it needs extra code to
  avoid overlap and to measure from the end of a run).

## R69. Coordination between copies: a lease + schedule row in the database (FR-412, SC-403)

- **Decision**: Table `job_leases`, one row per job name: `holder_id`, `lease_expires_at`,
  `next_due_at`, `last_started_at`, `last_finished_at`, `last_result`, `consecutive_failures`.
  A copy acquires the job with one atomic statement:
  `INSERT … ON CONFLICT (name) DO UPDATE … WHERE (job_leases.lease_expires_at <= now() OR holder_id = @me) AND job_leases.next_due_at <= now()`.
  One affected row means acquired. The holder renews the lease after every item
  (`lease_expires_at = now() + LeaseSeconds`), and releases it at the end of the run, setting
  `next_due_at = now() + interval`. A copy that finds the job not due or held sleeps until that
  time (bounded by the interval) instead of polling.
- **Takeover**: a stopped or crashed holder's lease lapses after `Jobs:LeaseSeconds` (default 120),
  so another copy takes over no later than that (FR-412). A graceful stop releases the lease at
  once with `next_due_at = now()`, so a surviving copy continues immediately (US3-5).
- **Clock**: lease and schedule columns use the **database clock** (`now()` inside the statement),
  so copies with different system clocks agree on who holds a job. The statements are the only
  place a database clock is used (see R75 for order rules).
- **Why `next_due_at` too**: without it, copy A runs at :00 and releases, and copy B, waking at
  :00.5, would acquire the free lease and run the same job again. The schedule in the row makes the
  run count independent of the number of copies.
- **Defence in depth**: a lease can be lost mid-run (a long pause longer than the lease). Order
  work is still safe, because every change is made under the order's `FOR UPDATE` row lock and
  re-checks the state it finds (FR-405, R71). The lease prevents duplicated *effort*; the row lock
  prevents duplicated *effect* (SC-403).
- **Rationale**: The database is the only shared coordination (spec assumption; no cache or lock
  service, `INT-04` stays deferred). One row and one statement are testable with two stores in one
  process.
- **Alternatives**: PostgreSQL advisory locks (session-bound: a pooled connection that dies is
  hard to reason about, no visible schedule, provider-specific, so against `D01`). `SELECT … FOR
  UPDATE SKIP LOCKED` on the row for the whole run (holds a transaction open for the entire run).
  Leader election for all jobs (one point of failure, more code).

## R70. Two kinds of job: an item job and a batch job (FR-404, FR-411, FR-416)

- **Decision**: An abstract `ItemJob` in Application runs the loop *discover → per item:
  tenant scope → handle → classify → record*. `ExpireOrdersJob` and `SettlePaymentsJob` are item
  jobs. `PurgeIdempotencyJob` is a batch job: it deletes in chunks and has no tenant items.
- **Discovery** (`IJobWorkSource`) returns only `(TenantId, ItemId)` pairs, at most `BatchSize`,
  oldest first (R72 gives the full order). It never loads names, emails or response bodies.
- **Per item**: a new DI scope is created from the root provider, `TenantContext.Use(tenantId)` is
  set before any data is touched, `CurrentUser` stays the `system` actor, and the correlation ID
  is the run's. The handler is an ordinary Application service, so everything it does goes through
  the repositories, the `Tenant` filter and the audit interceptor (FR-407, FR-411).
- **Rationale**: Splitting discovery from handling means a later queue (`INT-02`) can publish the
  `(tenant, id)` pairs and a consumer can call the same handler, with no change to the rules.
- **Alternatives**: Loading whole orders in discovery (cross-tenant reads of personal data).
  Looping over organizers and querying each with the filter on (strictly tenant-scoped, but one
  query per organizer per run, and "oldest first" and the batch limit then hold per organizer, not
  for the run). The ID-only discovery is recorded as a deviation in plan.md Complexity Tracking.

## R71. One settlement code path shared with the request paths (FR-402–FR-405, SC-404)

- **Decision**: The resolution code that today lives inside `OrderService`
  (`ResolvePendingPaymentAsync`, `Apply`, `SendReversalAsync`) moves unchanged into a new
  Application class `OrderSettlement` (`IOrderSettlement`). `OrderService` and `OrderAdminService`
  call it, and so do the jobs. It is a move, not a rewrite: the 004 tests must pass untouched.
  It gains two things:
  1. a return value `SettlementResult` (`Changed`, `ProviderUnreachable`, `NothingToDo`) so a run
     can count changed and skipped items (FR-418);
  2. `ExpireAsync(orderId)`: lock the order, `Order.ExpireIfDue(now)`, save. If another request
     already settled it, `ExpireIfDue` returns `false` and nothing is written (FR-405).
- **What the jobs call**: the expiry job calls `ExpireAsync`; the settlement job calls
  `ResolvePendingPaymentAsync(orderId, attendeeId: null)`. All rules (`EffectiveStatus`,
  `CompletePayment`, `ReverseLateCharge`, `RetryReversal`, "at most one refund per order") stay in
  `Order` and `OrderSettlement`. A parity test runs the same scenario through the GET path and the
  job and compares status, tickets, audit records and provider calls (SC-404).
- **Lost races** (FR-405): the settlement re-reads the order under the lock and only touches
  attempts that are still in flight. A `ConflictException.IsConcurrentChange` from the save is
  classified as *skipped*, not failed, and no failure is recorded.
- **Alternatives**: A second implementation in the job (forbidden by FR-404). Calling
  `IOrderService.ResolvePendingPaymentAsync` from the job (it works, but `OrderService` depends on
  `ICurrentUser` and the attendee scope; extracting keeps the job from depending on the attendee
  service).

## R72. Which orders a job picks, and the poison-item rule (FR-401–FR-403, FR-414, clarification)

- **Expiry job selects** orders with `status = awaiting_payment`, not soft-deleted, `hold_expires_at`
  ≤ `now − skew`, `payment_grace_ends_at` null or ≤ `now − skew`, and **no charge in flight**
  (`pending` or `unknown`). An order with an in-flight charge belongs to the settlement job.
  `Order.ExpireIfDue` is still the authority (it re-checks the same times under the lock).
- **Settlement job selects** orders (not soft-deleted) that have at least one attempt that
  `AttemptsToResolve` would return: `outcome = unknown`, or `outcome = pending` and
  `attempted_at < now − Orders:StalePaymentSeconds`. This covers charges, refunds and automatic
  reversals, on paid, awaiting and expired orders alike. A late charge on an expired order is
  found because its charge attempt is `unknown` (or its reversal is in flight). If the provider
  is unreachable, the order is left unchanged and found again (US1-6). An order whose grace has
  ended but whose charge is still unknown is **not** expired by the expiry job while the provider
  cannot answer; it stays awaiting in storage and is already `expired` everywhere it is read
  (FR-406, `EffectiveStatus`).
- **Order of work**: items without a failure record come first, then items whose backoff has ended;
  within each group the oldest first (`COALESCE(payment_grace_ends_at, hold_expires_at)` for expiry,
  `attempted_at` for settlement), ID as tie-break. One query, a left join on `job_item_failures`.
  An item whose `next_attempt_at` is in the future is not selected at all.
- **Poison item (clarification)**: a failed item gets or updates a `job_item_failures` row:
  `consecutive_failures + 1`, `next_attempt_at = now + min(cap, base × 2^(n−1))`
  (default base 60 s, cap 3600 s). A successful or no-op visit deletes the row. When the count
  reaches `Jobs:ItemFailuresBeforeAlert` (default 5), and at every further multiple of it, an
  `Error` log marked `ALERT job-item-failing` carries the job, item ID and tenant ID only
  (FR-410, FR-414). The item is never abandoned. Because healthy items sort first, a batch size of
  1 still processes a healthy item ahead of a poison one that has become due again (SC-408).
- **Orphan rows**: a failure row for an order that a request settled later is never visited again.
  The idempotency purge job also deletes failure rows not updated for 7 days (a constant, not a
  setting). A live poison item is updated at least once per cap (≤ 1 h), so it is never purged.
- **Alternatives**: Skipping an item after N failures (rejected by the clarification: items are
  never abandoned). A `failure_count` column on `orders` (changes a 004 table for job plumbing,
  and the job would write to orders outside the aggregate). In-memory backoff only (lost on
  restart, differs per copy).

## R73. Retry of a failed run and what counts as a failed run (FR-415, FR-422)

- **Decision**: *Item* exceptions are item failures (R72) and never fail the run. A *run* fails when
  the run itself cannot proceed: discovery throws, the lease cannot be renewed, or recording an
  item result throws (typically the database is unreachable). The loop retries a failed run up to
  `Jobs:RunRetryLimit` (default 3) times, waiting `RunRetryBaseSeconds × 2^(attempt−1)` (default
  2 s, 4 s, 8 s, cap 60 s) between attempts, keeping the lease. After the last attempt the run is
  logged as failed, `consecutive_failures` is incremented, and the job waits for its next due time.
  A run that ends normally resets `consecutive_failures` to 0. At `Jobs:RunFailuresBeforeAlert`
  (default 5) consecutive failed runs, and at every further multiple, an `Error` log marked
  `ALERT job-run-failing` is written (FR-422).
- **Rationale**: A single poison item must not trip the whole-job alert, and a database outage
  must not look like item failures. `consecutive_failures` is stored in the lease row, so the count
  is shared by copies and survives a restart.
- **Alternatives**: Counting a run as failed when every item failed (a single poison item would
  trip it). Keeping the count in memory (different per copy, resets on deploy).

## R74. Shutdown and interrupted items (FR-417, SC-407)

- **Decision**: The job loop passes the host's stopping token into the run. At shutdown the run
  checks the token **between items** (no new item starts), and the current item is cancelled
  through the same token. This is safe by construction: the item's database work is one
  transaction that rolls back on cancellation; a provider *lookup* is read-only; a provider
  *charge or refund* was already committed as `pending` in its first step (004, R59), so an
  interrupted one is simply found again as a stale `pending` attempt. The runner then releases the
  lease with `next_due_at = now()` using its own 5-second token, so another copy or the next start
  resumes at once.
- **Time**: items run well inside `HostOptions.ShutdownTimeout` (30 s, `OBS-06`): the longest item
  makes at most two provider calls of at most `Payments:TimeoutSeconds` (10 s) each.
- **Alternatives**: Letting the item finish ignoring the token (could exceed the shutdown time).
  A "draining" flag with a deadline (more state, same safety).

## R75. Time source and the "database clock" (edge case, FR-401)

- **Finding**: The spec says order times are measured "by the database clock the other features
  already use". Feature 004 does not use the database clock for orders: holds, grace and expiry are
  computed from `TimeProvider` in the application (and tests drive them with `FakeTimeProvider`).
- **Decision**: Order rules keep using `TimeProvider`, because FR-404 requires the job and the
  request path to decide the same way, and the domain methods take `now` from the caller. To meet
  the intent of the edge case ("no order is expired before its hold has ended even if two copies
  disagree by a few seconds"), the jobs apply `Jobs:ClockSkewToleranceSeconds` (default 5, range
  0–60): discovery and `ExpireIfDue` receive `now − tolerance`, so a copy whose clock runs fast
  never expires an order early. A copy whose clock runs slow just acts a few seconds later, which
  is inside SC-401's 2 minutes. Leases and schedules use the database clock (R69), where copies
  must agree.
- **Alternatives**: Moving order times to the database clock (rewrites 004 and its tests, and the
  domain would no longer be a pure function of `now`). No tolerance (an early expiry of a few
  seconds would break the edge case).

## R76. Idempotency purge (FR-408, FR-409, SC-405, SC-406)

- **Decision**: `IIdempotencyPurger.PurgeAsync(batchSize)` in Application, implemented in
  Infrastructure with raw SQL, in chunks of 500 rows until `BatchSize` rows are deleted or none
  are left:
  `DELETE FROM idempotency_records WHERE id IN (SELECT id FROM idempotency_records WHERE <eligible> ORDER BY expires_at, id LIMIT 500 FOR UPDATE SKIP LOCKED)`.
  *Eligible* = `state = 'completed' AND expires_at <= now`, or `state = 'in_progress' AND
  lease_expires_at <= now − Idempotency:LeaseSeconds` (a claim whose lease ended more than one full
  lease ago: its request has certainly stopped, and a takeover would treat it as new anyway).
  Each chunk is its own statement and transaction, short, and the token is checked between
  chunks, so a backlog clears over several runs without long locks (SC-406). It uses the
  existing `ix_idempotency_records_expires_at`.
- **Defaults**: interval 15 min, `BatchSize` 5000 per run (so 100 000 records clear in about 20
  runs; the spec's 200 is for order items and is refined here), range 1–100 000.
- **Log**: one line per run with the deleted count only (US2-5, FR-410). The statement never reads
  `response_body` and no code path loads a record.
- **`SKIP LOCKED`**: a row a request is claiming or completing at that moment is skipped, so a
  purge never waits for, or changes the outcome of, a request (FR-409).
- **Time**: this one uses the application `TimeProvider` (same as `EfIdempotencyStore`, which sets
  `expires_at` from it), so retention is measured by the clock that wrote it.
- **Alternatives**: `DELETE … WHERE expires_at <= now` in one statement (a very large backlog holds
  locks and bloats the WAL in one go). A PostgreSQL `pg_cron` or TTL partitioning (provider
  specific, against `D01`).

## R77. Settings (FR-420, `CB-04`)

- **Decision**: Section `Jobs`, bound to typed options and validated on start:

  | Key | Default | Range |
  |---|---|---|
  | `Jobs:Enabled` | `true` | master switch; `false` = this copy runs only the API (FR-419) |
  | `Jobs:LeaseSeconds` | 120 | 10–3600 |
  | `Jobs:RunRetryLimit` | 3 | 0–10 |
  | `Jobs:RunRetryBaseSeconds` | 2 | 1–60 |
  | `Jobs:ItemBackoffBaseSeconds` | 60 | 1–3600 |
  | `Jobs:ItemBackoffMaxSeconds` | 3600 | ≥ base, ≤ 86 400 |
  | `Jobs:ItemFailuresBeforeAlert` | 5 | 1–100 |
  | `Jobs:RunFailuresBeforeAlert` | 5 | 1–100 |
  | `Jobs:ClockSkewToleranceSeconds` | 5 | 0–60 |
  | `Jobs:OrderExpiry:Enabled` / `IntervalSeconds` / `BatchSize` | `true` / 60 / 200 | interval 5–86 400, batch 1–5 000 |
  | `Jobs:PaymentSettlement:Enabled` / `IntervalSeconds` / `BatchSize` | `true` / 60 / 200 | same |
  | `Jobs:IdempotencyPurge:Enabled` / `IntervalSeconds` / `BatchSize` | `true` / 900 / 5000 | batch 1–100 000 |

- **Cross-setting rule** (checked by the Api's timeout validator, which already owns such rules):
  `Jobs:LeaseSeconds` > 2 × `Payments:TimeoutSeconds` + 10, because the lease is renewed after each
  item and one item makes at most two provider calls. Failures name the full setting key.
- **No new secret**: nothing in this section is a credential (`SEC-04`).
- **Alternatives**: One shared interval (the purge and settlement need different rhythms). Runtime
  switches stored in the database (the spec asks for a switch without redeploying, which a
  configuration change plus restart satisfies, and a database switch would need an admin
  endpoint, out of scope).

## R78. Logs, metrics and alerts (FR-410, FR-418, FR-421, FR-422, SC-409, SC-410)

- **Logs**: source-generated `ILogger<T>` messages. A run opens a log scope with `CorrelationId`
  (the same property name the middleware uses) and `Job`. Messages: `JobRunStarted`,
  `JobRunCompleted` (job, found, changed, skipped, failed, duration ms), `JobRunFailed` (attempt
  number, exception type), `JobItemFailed` (job, `OrderId`, `TenantId`, exception), `JobDisabled`
  (once at start), `JobLeaseLost`. Alerts use `LogLevel.Error`, EventIds 5001 and 5002, and a
  fixed message prefix `ALERT`. Item exceptions are logged with the exception type and stack, but
  **never** the order, buyer or provider payload: the existing `SensitiveDataMasking` stays on, and a
  scan test (SC-409) asserts it.
- **Metrics**: one `System.Diagnostics.Metrics.Meter` named `Acme.Ticketing.Jobs` (in the BCL, no
  package). Counters `jobs.runs` (tag `result` = success/failed), `jobs.items` (tag `outcome` =
  found/changed/skipped/failed), histogram `jobs.run.duration` (seconds), observable gauges
  `jobs.last_run_timestamp` and `jobs.consecutive_failures`. The only tag is `job`: no tenant or
  order IDs, so cardinality stays tiny and nothing personal can leak. The Api adds
  `.AddMeter("Acme.Ticketing.Jobs")` in `OpenTelemetrySetup`, so the existing OTLP exporter ships
  them (`OBS-05`).
- **Audit**: no new audit action. Order changes use the existing `order.expired`, `order.paid`,
  `order.refunded`, `order.charge-reversed` records, written in the same save by the existing
  interceptor, with the `system` actor and the order's own tenant (the item scope sets it).
- **Job runs are not stored** beyond the lease row's last-run columns: the spec leaves it open,
  logs and metrics satisfy SC-410, and a run history table has no reader in this feature.
- **Alternatives**: A job-run table (storage with no consumer). Metric tags with tenant or order
  (unbounded cardinality, personal data risk).

## R79. Readiness stays independent of jobs (FR-423)

- **Decision**: No health check for jobs is added to the `ready` tag. A failing or disabled job
  changes only its logs, metrics and lease row. A test makes a job fail on every run and asserts
  `/health/ready` still answers 200.
- **Alternatives**: A `Degraded` job check (readiness would then report a clean-up failure, which
  the spec forbids; orchestrators may treat any non-Healthy as unready).

## R80. Correlation, scope and the system actor in a worker (FR-411, FR-418)

- **Decision**: Add `ICorrelationContextWriter.Use(string)` to Application, implemented by the Api's
  existing `CorrelationContext` (it already has a settable property) and registered with it, so
  Infrastructure can set the run's ID without referencing the Api. The job host sets it in every
  per-item scope to the run's correlation ID (a UUID v7 in `N` format, like the generated default),
  so the audit record of every change carries the same ID as the log lines of that run.
  `CurrentUser` is not set, so it is `system` and the audit interceptor's existing
  `bySystem` handling applies. `TenantContext.Use(tenantId)` is set first in each item scope.
- **Alternatives**: Moving `CorrelationContext` into Application (a larger move for one setter).

## R81. Test strategy (`TST-01`–`TST-05`)

- **Unit** (`UnitTests`): `JobBackoff` curve and cap, `JobsOptionsValidator` (every range names its
  key), `ItemJob` classification (changed/skipped/failed, lost race = skipped, shutdown stops
  between items, alert at the threshold) with NSubstitute stores, `OrderSettlement` moved tests,
  `PurgeIdempotencyJob` counting.
- **Integration** (`IntegrationTests`, real PostgreSQL via Testcontainers): `JobLeaseStoreTests`,
  `OrderExpiryJobTests`, `PaymentSettlementJobTests` (every state of 004, simulated gateway),
  `SettlementParityTests` (SC-404), `IdempotencyPurgeJobTests`, `TwoCopiesTests` (SC-403: two job
  hosts, 100 runs, no double refund or expiry), `PoisonItemTests` (SC-408), `ShutdownTests`
  (SC-407: 50 stop-in-the-middle iterations against the host service), `JobSettingsTests`
  (disabled job, API-only copy, invalid values stop the start naming the key), `JobReadinessTests`,
  `JobLogScanTests` (SC-409), `JobTenantScopeTests`, `JobsPerformanceTests` (SC-406,
  `Category=Performance`, local only). Jobs are driven by calling the job directly with a
  `FakeTimeProvider` where time matters; only the scheduling tests start the real hosted services.
- **Default factory**: `ApiFactory` sets `Jobs:Enabled=false`, so the existing 943 integration
  tests never see a background run; job tests create their own factory (as the spec's note on
  other settings already requires of 004 tests).
- **Architecture** (`ArchitectureTests`): Application's `Jobs` namespace must not reference
  `Microsoft.Extensions.Hosting`; hosted services only in Infrastructure.
- **Alternatives**: Starting the real timers in every test (non-deterministic, slow).
