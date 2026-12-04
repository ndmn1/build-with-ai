# 0021. One settlement code path, poison-item backoff and a skew-tolerant clock

- Status: Accepted
- Date: 2026-12-05
- Feature: 005-background-workers
- Related: R71, R72, R75; FR-402–FR-412; SC-402, SC-404

## Context

Feature 004 resolved unknown payment outcomes and expiry inside the request path (`OrderService`). The jobs must do the same
work without a second set of rules that could drift. One order that always fails must not stop the other orders, and a copy
whose clock runs fast must not expire an order early.

## Decision

- **`IOrderSettlement`** is the single code path: `ResolvePendingPaymentAsync`, `ExpireAsync` and `SendReversalAsync`. The
  resolution code moved out of `OrderService` unchanged in behaviour; request paths and jobs both call it. It looks the attempt
  up with the provider **outside** any transaction, then applies the result under the order's `FOR UPDATE` lock, re-reading what
  is still in flight, so a request and a job that meet on one order apply it once. The order rules stay in Domain
  (`Order.ExpireIfDue`, `CompletePayment`, `ReverseLateCharge`, …); the jobs hold none.
- **Poison items** are recorded in `job_item_failures` (job, tenant, item, count, last error type, next attempt). The wait is
  `min(cap, base × 2^(n−1))` (60 s base, 3600 s cap), discovery leaves an item out until its wait ends, and it comes back behind
  healthy items. A success clears the record, and a purge removes records not updated for seven days. At the fifth failure in a row
  the log carries `ALERT job-item-failing` with identifiers only.
- **Classification.** A lost race (`IsConcurrentChange`) is a skip, an unreachable provider is a skip that leaves the order
  unchanged for the next run, anything else is an item failure. Only discovery and recording failures fail the run.
- **Clock skew.** Order times are compared with `TimeProvider` minus `Jobs:ClockSkewToleranceSeconds` (5 s), so a fast clock never
  expires an order before its hold and grace have ended. An order is therefore expired within one interval plus the tolerance
  (65 s at the defaults), and nothing is ever expired early.

## Alternatives considered

- **A second implementation inside the jobs.** Rejected: two copies of the rules would drift (SC-404 compares them).
- **A transaction around the provider call.** Rejected: it would hold a lock and a connection for a network call (OBS-06).
- **Retry the same item at once.** Rejected: one poison item would use the whole batch every run.
- **The database clock for order rules too.** Rejected: tests and the rest of the code use `TimeProvider`; a tolerance covers
  the difference.

## Consequences

- A change to an order rule needs one test, in Domain, and both paths get it.
- A stuck item is visible in `job_item_failures` with its count and next attempt, never in logs with personal data.
- `OrderService` no longer needs the provider lookup code; its tests moved to `OrderSettlementTests`.
