# Contract: Job logs, metrics and alerts

**Feature**: 005 | **Requirements**: FR-410, FR-418, FR-421, FR-422, SC-409, SC-410 | **Research**: R78

All job output is logs and metrics. No endpoint, no screen. Nothing below may contain a buyer name or
email, a payment token, a provider payload or a stored response body; tests scan for them (SC-409).

## Log events

Every line of a run carries the log property `CorrelationId` (the run's ID, same name as the HTTP
middleware's) and `Job`. Messages are source-generated templates.

| Event | Level | Fields (template parameters) |
|---|---|---|
| `JobsDisabled` / `JobDisabled` | Information | job (once at start) |
| `JobRunStarted` | Debug | job, runId |
| `JobRunCompleted` | Information | job, found, changed, skipped, failed, durationMs, aborted |
| `JobRunFailed` | Warning (retrying) / Error (final) | job, attempt, exception type |
| `JobItemFailed` | Warning | job, `OrderId`, `TenantId`, exception (type and stack) |
| `JobItemSkipped` | Debug | job, `OrderId`, reason (`settled`, `provider-unreachable`, `lost-race`) |
| `JobLeaseLost` | Warning | job |
| `IdempotencyPurged` | Information | deleted count (and stale failure rows deleted) |

**Alerts** are `Error` with a fixed prefix so a log alert can match them:

| Event ID | Message prefix | When | Fields |
|---|---|---|---|
| 5001 | `ALERT job-run-failing` | consecutive failed runs reach `RunFailuresBeforeAlert` and every further multiple | job, consecutive count |
| 5002 | `ALERT job-item-failing` | an item's consecutive failures reach `ItemFailuresBeforeAlert` and every further multiple | job, `OrderId`, `TenantId`, count, exception type |

## Metrics (meter `Acme.Ticketing.Jobs`)

| Instrument | Type | Tags | Meaning |
|---|---|---|---|
| `jobs.runs` | counter | `job`, `result` (`success`, `failed`, `aborted`) | finished runs |
| `jobs.items` | counter | `job`, `outcome` (`found`, `changed`, `skipped`, `failed`) | items of all runs |
| `jobs.run.duration` | histogram (s) | `job` | duration of a run |
| `jobs.last_run_timestamp` | observable gauge (Unix s) | `job` | start of the last run in this copy |
| `jobs.consecutive_failures` | observable gauge | `job` | failed runs in a row (from the lease row) |

The only tag besides `result` and `outcome` is `job`: never tenant, order or user. Exported by the
existing OTLP metric reader once `OpenTelemetrySetup` adds the meter (`OBS-05`).

## Operator questions and where the answer is

| Question (SC-410) | Answer |
|---|---|
| When did a job last run and how long did it take? | `JobRunCompleted` log, `jobs.last_run_timestamp`, `jobs.run.duration` |
| Did it fail? How many times in a row? | `jobs.consecutive_failures`, `JobRunFailed`, alert 5001 |
| Is an order stuck? | alert 5002 with the order and tenant IDs |
| Is a job off? | the `JobDisabled` line at start; no `jobs.runs` for it |
