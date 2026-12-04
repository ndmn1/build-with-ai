# Feature Specification: Background Workers

**Feature Branch**: `005-background-workers`

**Created**: 2026-12-04

**Status**: Draft

**Input**: User description: "005 Background workers"

## Clarifications

### Session 2026-12-05

- Q: When one order fails on every run, what should the job do with it on later runs? → A: Keep retrying it, but behind items that have not failed, with each repeat failure waiting longer up to a cap; log an error once it passes a set number of consecutive failures.

## User Scenarios & Testing *(mandatory)*

Actors in this feature:

- **Operator**: the person who runs the service. They set how often each background job runs, switch a job off, and watch whether jobs succeed.
- **Organizer** and **attendee**: they never call a background job. They see its results: an order that was left unpaid is "expired" and its tickets are on sale again, and a payment or refund that was stuck is settled without anyone opening the order.
- **The system**: the actor named on every change a background job makes.

Feature 004 made orders correct without any timer: an order whose hold has ended is treated as expired the moment anyone looks at it, and a payment or refund with an unknown outcome is resolved when someone opens the order. This feature adds the work that happens when nobody looks, and the clean-up of data that has served its purpose. Correctness of orders does not depend on it, and switching a job off must never make the service wrong.

### User Story 1 - Orders settle without anyone opening them (Priority: P1)

An attendee starts an order and never pays. A little later an attendee pays but the payment provider never answers, and the attendee closes the app. A refund is started and the provider is unreachable at that moment. Nobody opens these orders again. The service finds them by itself: an unpaid order past its hold is recorded as "expired", a payment or refund with an unknown outcome is checked with the provider and settled, and a late charge on an expired order is refunded.

**Why this priority**: It closes the open ends feature 004 left on purpose. Money can be stuck in an unknown state, and orders stay "awaiting payment" in the database and in reports until someone happens to open them. It is the reason the feature exists.

**Independent Test**: Create orders in each state (unpaid past its hold, payment unknown past the extra period, payment unknown and confirmed by the provider, refund unknown, late charge), make no request about them, let the job run, and check each order's status, tickets, audit records and the provider's record of charges and refunds.

**Acceptance Scenarios**:

1. **Given** an order awaiting payment whose hold ended, with no payment in progress, **When** the expiry job runs, **Then** the order is recorded as "expired" with the system as actor, an audit record is written in the same step, and its tickets stay available as they already were.
2. **Given** an order whose payment outcome is unknown and whose extra period has not ended, **When** the job runs and the provider confirms the charge, **Then** the order becomes "paid" and its tickets are issued, exactly as if the attendee had opened the order.
3. **Given** the same order, **When** the provider reports no charge, or the extra period has ended without a confirmed charge, **Then** the order is recorded as "expired" and its tickets become available.
4. **Given** an order whose refund or reversal has an unknown outcome, **When** the job runs, **Then** the outcome is looked up and the refund is completed, failed or restarted by the same rules as feature 004, with at most one refund asked of the provider per order.
5. **Given** an order that was already settled by a request a moment before the job reaches it, **When** the job reaches it, **Then** the job changes nothing and does not fail.
6. **Given** the provider is unreachable, **When** the job runs, **Then** orders with an unknown outcome are left as they are and tried again on the next run, and no order is wrongly expired or marked paid.

---

### User Story 2 - Used-up idempotency records are removed (Priority: P1)

Every purchase, payment and refund leaves a stored record so a repeated request gets the same answer. These records, including the stored response with the buyer's name and email, are only needed for 24 hours. A job deletes the ones whose time is up, so personal data does not stay longer than promised and the table does not grow without end.

**Why this priority**: Feature 004 promised in writing that these rows are purged and that their personal data does not outlive the retention period. Until this job exists that promise is not kept.

**Independent Test**: Create records that are well past their end time, just past it, still valid and still being processed; run the job; check that exactly the finished, expired ones are gone and no request is affected.

**Acceptance Scenarios**:

1. **Given** completed records whose retention has ended, **When** the purge job runs, **Then** they are deleted.
2. **Given** a record that is still valid, or one whose request is still being processed (its claim is not over), **When** the job runs, **Then** it is not deleted.
3. **Given** a client repeats a request whose record was purged, **When** it arrives, **Then** it is treated as a new request, as the retention rule says.
4. **Given** a very large number of expired records, **When** the job runs, **Then** it deletes them in bounded batches over time, and the service stays responsive to normal requests.
5. **Given** a purge run, **When** it finishes, **Then** how many records it deleted is recorded in the log, and no log line holds a stored response body.

---

### User Story 3 - Jobs run safely, once, and stop cleanly (Priority: P1)

The service may run as several copies at once, be restarted during a deployment, or be stopped while a job is half-way. A job must never run twice at the same time on different copies, one failing item must not stop the rest, a failing job is retried a limited number of times, and stopping the service during a run ends it cleanly without losing or double-applying work.

**Why this priority**: The jobs touch money and ticket availability. A job that runs twice at once, or that is killed half-way and leaves an order in between states, is worse than no job.

**Independent Test**: Start two copies against one database and check that a job's work is done once; make one item fail and check that the others still complete; stop the service in the middle of a run and check that it exits within the shutdown time and that the next start finishes what was left.

**Acceptance Scenarios**:

1. **Given** two copies of the service running, **When** a job is due, **Then** only one copy runs it at a time, and if that copy stops, another takes over by the next due time.
2. **Given** a run that meets one order that fails, **When** the run continues, **Then** the other orders are still processed, the failure is logged with the order and tenant, and the order is tried again on a later run, behind items that have not failed.
3. **Given** a whole run that fails, for example because the database is unreachable, **When** it fails, **Then** it is retried up to a set limit with growing waits, then reported as failed and left to the next scheduled run; the service itself keeps running.
4. **Given** the service is asked to stop during a run, **When** the stop begins, **Then** the run stops taking new items, finishes or abandons the current one safely, and the service ends within the shutdown time.
5. **Given** an item was abandoned at shutdown, **When** the service starts again, **Then** the next run picks it up and the result is the same as if it had never been interrupted.
6. **Given** each run, **When** it starts and ends, **Then** it has its own correlation identifier in every log line it writes, and the log names the job, the counts of items found, changed, skipped and failed, and the time taken.

---

### User Story 4 - The operator controls and sees the jobs (Priority: P2)

An operator can set how often each job runs, how many items it handles in one run, switch a job off, and see from logs and metrics when each job last ran, how long it took, and whether it succeeded.

**Why this priority**: The jobs work without it, but a job that cannot be tuned, switched off in an incident or observed will not be trusted in production.

**Independent Test**: Start the service with different settings (interval, batch size, a job disabled, an invalid value) and check that each takes effect, that a disabled job never runs, and that an invalid value stops the start with a clear message.

**Acceptance Scenarios**:

1. **Given** a job is switched off in the settings, **When** the service runs, **Then** that job never runs, the other jobs do, and the log says once at start that it is off.
2. **Given** an interval or batch size outside the allowed range, **When** the service starts, **Then** it refuses to start and names the setting, in line with how the other settings are checked.
3. **Given** jobs are running, **When** an operator looks at the logs and metrics, **Then** for each job they can see the last run time, duration, items processed and failed, and consecutive failures.
4. **Given** a job has failed on every run for a set number of runs in a row, **When** that point is reached, **Then** a clearly marked error is logged so an alert can be set on it.
5. **Given** the service reports whether it is ready, **When** a job is failing, **Then** the service stays ready: a failing clean-up must not take the API out of service.

---

### Edge Cases

- A hold ends while an attendee's pay request is in flight: the job must never expire an order that has a payment in progress or an unknown outcome inside its extra period. Only the pay flow or the grace rules of feature 004 may decide those.
- Many orders become due at once (for example the end of a large on-sale): runs process a bounded batch, the rest wait for the next run, and an old backlog is cleared over several runs, oldest first.
- The clock moves or two copies disagree on the time by a few seconds: no order may be expired before its hold and any extra period have ended, as measured by the service clock the other features already use, with a small tolerance for clock difference between copies.
- An event was deleted or a tenant was disabled after the order was placed: the job still settles the order's money and status, and writes the audit record in the order's own organizer.
- The same order is picked by the job and by an attendee's request in the same moment: exactly one of them changes it, the other sees the new state and does nothing.
- One order fails on every run (a "poison" item): it is retried with growing waits behind healthy items, so 100 healthy orders are still settled on time, and it is settled as soon as its cause clears.
- A job takes longer than its interval: the next run does not start on top of it; it starts at the next due time after the first ends.
- The provider is slow rather than down: each lookup has its own time limit so one slow order does not use up the whole run.
- Idempotency records for requests that are still being processed (a long payment) are never purged by their end time alone.
- Switching a job off, or an outage lasting days: when the job is back, it must catch up from the old backlog without a burst of load, and the results must be the same as if it had run on time.

## Requirements *(mandatory)*

### Functional Requirements

**Order expiry and settlement**

- **FR-401**: The service MUST periodically find orders awaiting payment whose hold has ended and which have no payment in progress or with an unknown outcome, and record each as "expired" with the system as actor. Each change MUST write its audit record in the same all-or-nothing step.
- **FR-402**: The service MUST periodically find orders with a payment whose outcome is unknown and settle each by the same rules as feature 004 (confirmed → "paid" with tickets issued; no charge, or extra period ended → "expired"; provider unreachable → unchanged). The result MUST be identical to the one produced when an attendee or organizer opens the order.
- **FR-403**: The service MUST periodically find refunds and reversals with an unknown outcome and a charge confirmed after expiry that has not been reversed, and resolve them by the same rules as feature 004, asking the provider for at most one refund per order and sending a new reversal attempt where feature 004 requires one.
- **FR-404**: A job MUST use the same domain rules and the same resolution as the request paths. It MUST NOT contain its own copy of the rules for expiry, payment lookup, refund or reversal, so that a job and a request cannot disagree.
- **FR-405**: A job MUST NOT change an order that a request has already settled, and MUST NOT fail because of it. When a job and a request reach one order at the same moment, exactly one of them applies the change.
- **FR-406**: Recording an expiry MUST NOT change what availability, listings, payment or ticket counts show. These are already correct without the job; the job only makes the stored status match.
- **FR-407**: Every order changed by a job MUST have the system as actor in its audit record, with the old and new status, and the organizer of the order as the tenant of that record.

**Clean-up**

- **FR-408**: The service MUST periodically delete idempotency records whose retention time has ended and whose request is not still being processed, in bounded batches.
- **FR-409**: A purge MUST NOT change the outcome of any request: a repeated request after purge is a new request, and a request still in progress keeps its record.
- **FR-410**: No log line, metric or audit record written by a job MAY contain a stored response body, a buyer's name or email, or a payment token. Logs MAY hold order, tenant and job identifiers.

**Running jobs**

- **FR-411**: Every job MUST run in its own scope of dependencies per run, and where it handles an order or tenant item, that item MUST be handled in that organizer's own tenant scope. A job MUST NOT read or change data across organizers inside one unit of work. The only cross-organizer reads allowed are finding due items, which returns identifiers only and no personal data, and the purge of expired records; every change is made inside one organizer's scope.
- **FR-412**: A job MUST NOT run at the same time on two copies of the service. If the copy holding a job stops or fails, another copy MUST be able to take it over no later than a set time after it stopped.
- **FR-413**: The next run of a job MUST NOT begin while the previous run of the same job is still going.
- **FR-414**: A failure on one item MUST NOT stop the run for the other items. The failed item MUST be logged with its identifier and tenant and be tried again on a later run. An item that keeps failing MUST stay eligible (it is never abandoned), but MUST be ordered behind items that have not failed, and the wait before each further attempt MUST grow with each consecutive failure up to a set cap, so it cannot starve other items. An item that fails a set number of runs in a row MUST write a clearly marked error (item and tenant identifiers only, per FR-410) that an alert can be set on.
- **FR-415**: A run that fails as a whole MUST be retried up to a set limit with growing waits, then logged as failed and left to the next scheduled run. A failing job MUST NOT stop the service or other jobs.
- **FR-416**: A run MUST handle at most a set number of items, oldest first, so a backlog cannot starve other work, and MUST apply a time limit to each call to the payment provider.
- **FR-417**: On shutdown a run MUST stop taking new items, end the current item safely, and let the service stop within the shutdown time. An item interrupted at shutdown MUST be left in a state that the next run completes with the same result.
- **FR-418**: Each run MUST have its own correlation identifier in every log line it writes, and MUST log the job name, items found, changed, skipped and failed, and the duration.
- **FR-419**: Runs MUST NOT start on service start before the service has finished its own start-up checks, and MUST NOT run in a copy configured to run only the API.

**Settings and visibility**

- **FR-420**: For each job, an operator MUST be able to set whether it is on, how often it runs, and how many items it handles per run. Defaults MUST be given for all of them, and invalid values MUST stop the service from starting with a message that names the setting.
- **FR-421**: The service MUST expose for each job its last start time, duration, items handled and failed, and the number of runs in a row that failed, through logs and metrics.
- **FR-422**: A job that fails a set number of runs in a row MUST write a clearly marked error that an alert can be set on.
- **FR-423**: A failing or switched-off job MUST NOT make the service report itself as not ready.

### Key Entities *(include if feature involves data)*

- **Job**: a named, recurring piece of background work (order expiry, payment and refund settlement, idempotency purge). Attributes: name, on or off, interval, batch size, retry limit, maximum item wait, item failure count before alert. It has no data of its own to show to API users.
- **Job run**: one execution of a job. Attributes: job, correlation identifier, start and end time, items found, changed, skipped and failed, result. Kept in logs and metrics; whether it is also stored is decided in planning.
- **Job lease**: the record that says which copy of the service currently holds a job and until when, so that only one copy runs it. Time-limited, so a stopped copy cannot hold a job for ever.
- **Order** (feature 004): changed by the jobs from "awaiting payment" to "expired", or settled from an unknown payment or refund state. No new fields are required by the specification.
- **Idempotency record** (feature 004): deleted by the purge job once its retention has ended and its request is finished.
- **Audit record** (feature 002): written for each order changed by a job, with the system as actor.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-401**: An unpaid order is recorded as "expired" within 2 minutes of the time its hold ends (plus any extra period) in at least 99 % of cases, with default settings and no outage.
- **SC-402**: In a test with orders in every state of feature 004, a run of the jobs leaves 0 orders awaiting payment past their hold, 0 payments or refunds with an unknown outcome that the provider can settle, and 0 confirmed late charges without a reversal.
- **SC-403**: No order ever receives two refunds or two expiries, even with two copies of the service running the jobs against the same data for 100 runs.
- **SC-404**: For every order a job changed, the result is the same as when the same order is settled through a request, in 100 % of the compared cases (status, tickets, audit record, provider calls).
- **SC-405**: After the retention time, no idempotency record that has finished remains for more than one purge interval, and none that is still being processed is deleted.
- **SC-406**: With 100 000 expired idempotency records and 10 000 expired orders waiting, normal requests keep their usual response time (no more than 10 % slower at the 95th percentile) while the jobs clear the backlog.
- **SC-407**: The service stops within its shutdown time, in 100 % of 50 tests that stop it in the middle of a run, and the next start finishes the work with no order left in an in-between state.
- **SC-408**: One failing item out of 100 does not stop the other 99 from being processed, in 100 % of tests. An item that fails on 10 runs in a row never prevents a healthy item behind it from being processed in the same run, even when the batch size is 1.
- **SC-409**: No log line, metric or audit record from a job run contains a buyer's name or email, a payment token or a stored response body, checked by tests that scan them.
- **SC-410**: An operator can find, for each job, when it last ran, how long it took and whether it failed, from the logs and metrics alone, and can switch a job off without redeploying.

## Assumptions

- The jobs are part of the existing service, started with it, and run in every copy unless a copy is set to run only the API. No separate worker service and no message queue are added; the queue (INT-02) stays deferred to Phase 2 and the jobs are designed so a queue can take their work later without changing the rules.
- The jobs use the database as the only shared coordination between copies of the service. No cache or lock service is added (INT-04 stays deferred).
- The default intervals are every minute for order expiry and settlement and every 15 minutes for the idempotency purge; the default batch size is 200 items; the default retry limit is 3 with growing waits; the default shutdown wait is 30 seconds; the default number of failed runs in a row before an alert is 5. All are settings, and the planning step may refine the numbers.
- The jobs reuse the extra period for unknown payments (10 minutes after the hold, from feature 004), the idempotency retention (24 hours) and the one-order-one-refund rule. They add no new business rule for orders.
- The system actor already exists from feature 004 (automatic refund of a late charge) and is reused for every job change.
- Job results are visible through logs and metrics only. There is no API endpoint and no screen for jobs in this feature; any such view belongs to a later feature.
- Notifications to attendees when an order expires or a refund completes (INT-06) are out of scope and stay deferred.
- Ticket availability and order status are already correct without the jobs (feature 004); the jobs are not on the critical path of any request.
- Cleaning other data (audit records, soft-deleted rows) is out of scope: audit records are append-only, and no retention period is set for the other tables.
- The jobs are covered by the same rules as the rest of the service: tenant isolation, audit trail, tests with the coverage gate, and an entry for INT-01 in the compliance report.
