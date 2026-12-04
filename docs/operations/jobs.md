# Background jobs

Three jobs run inside the API process (feature 005, [ADR 0020](../adr/0020-in-process-jobs-with-database-lease.md)):

| Job | What it does | Default interval | Default batch |
|---|---|---|---|
| `order-expiry` | Marks unpaid orders `expired` once their hold and grace period have ended | 60 s | 200 orders |
| `payment-settlement` | Asks the provider about charges, refunds and reversals whose outcome is unknown or stale, and applies the answer | 60 s | 200 orders |
| `idempotency-purge` | Deletes expired idempotency records and stale job failure records | 900 s | 5 000 records |

Every copy of the service runs all three; a lease in the database keeps one runner per job. Jobs use the same code as the
request paths (`IOrderSettlement`), so an order ends in the same state whether a request or a job settles it.

## Settings

Section `Jobs`, in `appsettings.json` or environment variables (`Jobs__LeaseSeconds=120`). Invalid values stop the service at
start and name the key. Changes apply on restart.

| Key | Default | Range / rule |
|---|---|---|
| `Jobs:Enabled` | `true` | `false` = this copy runs only the API |
| `Jobs:LeaseSeconds` | 120 | 10–3600, and greater than `2 × Payments:TimeoutSeconds + 10` |
| `Jobs:RunRetryLimit` | 3 | 0–10 (0 = one attempt) |
| `Jobs:RunRetryBaseSeconds` | 2 | 1–60, doubles per retry |
| `Jobs:ItemBackoffBaseSeconds` | 60 | 1–3600 |
| `Jobs:ItemBackoffMaxSeconds` | 3600 | at least the base, at most 86 400 |
| `Jobs:ItemFailuresBeforeAlert` | 5 | 1–100 |
| `Jobs:RunFailuresBeforeAlert` | 5 | 1–100 |
| `Jobs:ClockSkewToleranceSeconds` | 5 | 0–60 |
| `Jobs:OrderExpiry:Enabled` / `IntervalSeconds` / `BatchSize` | `true` / 60 / 200 | interval 5–86 400, batch 1–5 000 |
| `Jobs:PaymentSettlement:Enabled` / `IntervalSeconds` / `BatchSize` | `true` / 60 / 200 | same |
| `Jobs:IdempotencyPurge:Enabled` / `IntervalSeconds` / `BatchSize` | `true` / 900 / 5 000 | batch 1–100 000 |

## Switching jobs off

- One copy: `Jobs__Enabled=false`. The log has one line, "Background jobs are off in this instance", and the API serves as usual.
- One job, every copy: `Jobs__PaymentSettlement__Enabled=false` (or `OrderExpiry`, `IdempotencyPurge`). The log has one
  `Job … is switched off` line per job at start, and the job gets no lease row.

Orders stay correct with a job off: a read, a cancel or a payment of an order still settles it, and availability is computed
from time, so an expired order frees its tickets whether or not the job has recorded it.

## Where to look

Logs (all lines of a run carry `CorrelationId` and `Job`; no buyer name, email, payment token or response body ever appears):

| Event | Level | Meaning |
|---|---|---|
| `Job … run completed: found, changed, skipped, failed, took, aborted` | Information | one per run |
| `Job … run attempt N failed … retrying` | Warning | discovery or recording failed; retried |
| `Job … run failed after N attempts` | Error | the run failed; the next run is one interval later |
| `Job … item {OrderId} of organizer {TenantId} failed` | Warning | one order failed; others went on |
| `ALERT job-run-failing` (event 5001) | Error | failed runs in a row reached `RunFailuresBeforeAlert` |
| `ALERT job-item-failing` (event 5002) | Error | one order failed `ItemFailuresBeforeAlert` times in a row |
| `Job … lost its lease; the run stops` | Warning | another copy took over; check clocks and `Jobs:LeaseSeconds` |

Metrics, meter `Acme.Ticketing.Jobs`, tags `job`, `result`, `outcome` only: `jobs.runs`, `jobs.items`, `jobs.run.duration`,
`jobs.last_run_timestamp`, `jobs.consecutive_failures`.

The schedule and last result of every job:

```sql
SELECT name, holder_id, last_started_at, last_finished_at, last_result, consecutive_failures, next_due_at, lease_expires_at
FROM job_leases ORDER BY name;
```

`holder_id` is empty between runs. A job whose `next_due_at` is far in the past and whose `holder_id` is set is running, or its
holder died: another copy takes it when `lease_expires_at` has passed.

## A stuck order

An order that fails again and again is in `job_item_failures`, which waits longer after each failure (60 s, 120 s, 240 s … up
to `Jobs:ItemBackoffMaxSeconds`) so it never blocks the others:

```sql
SELECT job_name, tenant_id, item_id AS order_id, consecutive_failures, last_error, last_failed_at, next_attempt_at
FROM job_item_failures ORDER BY consecutive_failures DESC, last_failed_at;
```

`last_error` is an exception type name only. Find the cause in the log line `item {OrderId} … failed` (it has the exception and
stack). Once the cause is fixed the order is retried when `next_attempt_at` passes, and its record is cleared on success.
Records not updated for seven days are removed by the purge job.

## Alerts (`OPS-03`)

Alerts are log events with a fixed prefix (`ALERT job-run-failing`, `ALERT job-item-failing`) and the metric
`jobs.consecutive_failures`. They are the inputs for the alert rules that Phase 3 sets up in a deployed environment; nothing
pages anyone yet.
