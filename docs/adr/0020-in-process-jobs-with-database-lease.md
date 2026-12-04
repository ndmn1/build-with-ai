# 0020. In-process jobs with a database lease and schedule

- Status: Accepted
- Date: 2026-12-05
- Feature: 005-background-workers
- Related: R68, R69, R73, R74, R76, R80; INT-01, INT-02 (deferred), OBS-06, SEC-06; FR-401–FR-423; SC-401, SC-403

## Context

Feature 004 left three pieces of housekeeping to a background worker: expiring unpaid orders, settling payment outcomes that
stayed unknown, and purging expired idempotency records. The service runs as several copies behind a load balancer, so a
job must run on one copy at a time, survive a copy that dies, and stop cleanly when a copy is shut down. The queue
(`INT-02`) is deferred to Phase 2, so jobs cannot be messages yet.

## Decision

- **One `BackgroundService` per job** (`JobHostedService`, Infrastructure) that owns that job's schedule. The loop waits for
  `ApplicationStarted`, so no run starts before the start-up checks. It is a loop, not a timer, so a run longer than its interval
  never overlaps itself. The job code (`ExpireOrdersJob`, `SettlePaymentsJob`, `PurgeIdempotencyJob`) is plain Application code
  behind `IBackgroundJob`; Application never references `Microsoft.Extensions.Hosting` (an architecture test enforces it).
- **A lease and schedule row per job** in `job_leases`. A copy takes a job with one atomic
  `INSERT … ON CONFLICT DO UPDATE … WHERE`: it succeeds only when the job is due and the lease has lapsed or is already its
  own, so two copies racing for one due job give exactly one winner. Every time comes from the database clock (`now()`), so
  copies with different system clocks agree on who holds a job. `next_due_at` is measured from the **end** of a run.
- **The lease outlives a run.** It is renewed after every item and while a failed run waits to retry. `Jobs:LeaseSeconds` must
  exceed two provider calls (`2 × Payments:TimeoutSeconds + 10`), checked at start-up. A copy that dies without releasing is
  replaced when its lease lapses, at most `Jobs:LeaseSeconds` later.
- **Graceful shutdown.** A stop aborts the run between items (never inside one), then releases the lease under its own 5 s token
  with `next_due_at = now`, so another copy takes over at once. Every order is left in its old or its new state; an interrupted
  provider call is a stale `pending` attempt that the settlement job resolves later.
- **Run failures** (discovery or recording fails) are retried with growing waits while the lease is kept, then logged and counted
  in `consecutive_failures`. Item failures are not run failures (ADR 0021). Alerts are the log events 5001 and 5002.
- **Switches and health.** `Jobs:Enabled` turns every job off in a copy, `Jobs:<Job>:Enabled` turns one off. Jobs have no
  health check: a failing job must not take the API out of rotation (FR-423).
- **Tenant scope.** Discovery reads IDs across tenants with the tenant filter ignored and selects no personal field. Each item
  then runs in its own scope with the order's tenant and the `system` actor, so every query, audit record and failure row is
  tenant-scoped (constitution I04).

## Alternatives considered

- **Hangfire or Quartz.** Rejected: a new package (and lock-file change) and a second store for what is three small loops.
- **PostgreSQL advisory locks.** Rejected: a lock dies with its connection, which hides a stuck holder, and gives no place for the
  schedule, the last result or the failure count that operations needs to read.
- **An external scheduler calling an endpoint.** Rejected for now: one more moving part, and the endpoint would need its own
  protection. Revisit with the queue in Phase 2.
- **A cron expression per job.** Rejected: a fixed interval from the end of the last run is simpler and cannot overlap.

## Consequences

- Adding a copy needs no configuration; the lease keeps one runner per job.
- A job's schedule and health are visible with one query on `job_leases` (`docs/operations/jobs.md`).
- When the queue arrives (`INT-02`), `IJobWorkSource` is the seam: it can publish messages instead of returning IDs, and
  `IJobLeaseStore` can move to a cache (`INT-04`) without touching a job.
- Timing depends on the database clock only; the application clock (`TimeProvider`) is used for order rules and tests.
