# Contract: Coordination, schedule and backoff

**Feature**: 005 | **Requirements**: FR-412, FR-413, FR-414, FR-415, FR-417 | **Research**: R69, R72, R73, R74

The behaviour that the lease store, the host and the item loop guarantee. Tests in
`JobLeaseStoreTests`, `TwoCopiesTests`, `PoisonItemTests`, `ShutdownTests` assert each line.

## Lease and schedule (`IJobLeaseStore`)

| Operation | Rule |
|---|---|
| `TryAcquireAsync(name, holder)` | One statement. Succeeds when `next_due_at <= db now` **and** (`lease_expires_at <= db now` **or** `holder_id = holder`). Sets `holder_id`, `lease_expires_at = now + LeaseSeconds`, `last_started_at = now`. A first call for a new name creates the row, due now. Returns `Acquired`, `NotDue(next_due_at)` or `Held(lease_expires_at)` |
| `RenewAsync(name, holder)` | Extends the lease while `holder_id = holder`. Returns false when the lease was lost: the run stops taking items and ends as `aborted`, and nothing already committed is undone |
| `ReleaseAsync(name, holder, result, nextDue)` | Only when `holder_id = holder`. Clears the holder and sets `last_finished_at`, `last_result`, `next_due_at` and `consecutive_failures` (0 on `success` and `aborted`, +1 on `failed`) |

- At most one holder per job at any instant. Two stores racing for one due job: exactly one gets
  `Acquired` (test: 50 rounds).
- A holder that stops without releasing is replaced no later than `LeaseSeconds` after its last renew.
- A graceful stop releases with `result = aborted`, `next_due_at = db now`, so another copy runs the job at
  once (US3-5).
- A run that takes longer than the interval does not overlap: `next_due_at` is set when the run ends
  (FR-413).

## Run retry (`JobHostedService`)

```text
attempt 1 → fails at run level → wait base × 1 → attempt 2 → … → attempt (limit + 1) fails
  → log JobRunFailed(final) · release(result = failed, next_due = now + interval)
```

Waits are `RunRetryBaseSeconds × 2^(k−1)`, capped at 60 s, and the lease is kept (and renewed) while
waiting. `RunRetryLimit = 0` means one attempt, no retry. Shutdown during a wait ends the run as
`aborted`. A failed run never stops the service or another job (FR-415).

## Item order and backoff (`IJobWorkSource`, `IJobItemFailureStore`)

1. Select eligible items: qualifying rows, minus rows whose failure record has `next_attempt_at > now`.
2. Order: no failure record first; then oldest first; then ID. Take `BatchSize`.
3. After a failure: `consecutive_failures + 1`, `next_attempt_at = now + min(ItemBackoffMaxSeconds,
   ItemBackoffBaseSeconds × 2^(n−1))`.
4. After a success, a no-op or a lost race: the failure record is deleted (a lost race leaves none).
5. The item is never dropped from eligibility: when `next_attempt_at` passes it is selected again, behind
   healthy items.

Example with `ItemBackoffBaseSeconds=60`, cap 3600: failure waits are 60, 120, 240, 480, 960, 1920, 3600,
3600, … seconds.

## Shutdown

| Moment | What happens |
|---|---|
| between items | no new item starts; the run ends `aborted`; lease released with `next_due_at = now` |
| inside a database transaction | cancelled; the transaction rolls back (nothing half applied) |
| inside a provider lookup | cancelled; nothing was written |
| inside a provider charge or refund call | cancelled; its `pending` attempt was committed first and is resolved by a later run as a stale `pending` attempt (004 R59) |

The service ends within `HostOptions.ShutdownTimeout` (30 s). Releasing the lease uses its own 5-second
token, so a cancelled run can still hand the job over.
