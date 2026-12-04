# Contract: Job settings (`Jobs`)

**Feature**: 005 | **Requirements**: FR-419, FR-420, FR-423 | **Checklist**: `CB-04`, `INT-01`

The settings are the operator's only control over the jobs. There is no API endpoint (spec Assumptions).
A change takes effect on restart; switching a job off needs no redeploy of code.

```jsonc
// appsettings.json (all values below are the defaults; none is a secret)
"Jobs": {
  "Enabled": true,                       // false: this copy runs only the API
  "LeaseSeconds": 120,
  "RunRetryLimit": 3,
  "RunRetryBaseSeconds": 2,
  "ItemBackoffBaseSeconds": 60,
  "ItemBackoffMaxSeconds": 3600,
  "ItemFailuresBeforeAlert": 5,
  "RunFailuresBeforeAlert": 5,
  "ClockSkewToleranceSeconds": 5,
  "OrderExpiry":       { "Enabled": true, "IntervalSeconds": 60,  "BatchSize": 200 },
  "PaymentSettlement": { "Enabled": true, "IntervalSeconds": 60,  "BatchSize": 200 },
  "IdempotencyPurge":  { "Enabled": true, "IntervalSeconds": 900, "BatchSize": 5000 }
}
```

Environment form: `Jobs__Enabled=false`, `Jobs__OrderExpiry__IntervalSeconds=30`.

## Ranges and start-up validation

Ranges are in [research.md R77](../research.md). An invalid value stops the start, and the message names
the full key, in the style of the other sections:

```text
Jobs:OrderExpiry:IntervalSeconds must be between 5 and 86400.
Jobs:ItemBackoffMaxSeconds must be at least Jobs:ItemBackoffBaseSeconds (60).
Jobs:LeaseSeconds (30) must be greater than 2 × Payments:TimeoutSeconds + 10 (30).
```

## Behaviour of the switches

| Setting | Effect | Visible as |
|---|---|---|
| `Jobs:Enabled=false` | no job loop is registered; the API runs normally | one `Information` line at start: "Background jobs are off in this instance" |
| `Jobs:<Job>:Enabled=false` | that job's loop is not started; the others run | one `Information` line per disabled job at start (US4-1) |
| `IntervalSeconds` | time from the end of a run to the next due time | lease row `next_due_at` |
| `BatchSize` | most items one run handles | `jobs.items{outcome=found}` ≤ batch size |

A disabled or failing job never changes readiness (`/health/ready`, FR-423). Phase 2 note: a queue
(`INT-02`) would replace the *discovery* step only; these settings keep their meaning.
