# Research: Orders and Ticket Purchase

**Feature**: 004-orders-purchase | **Date**: 2026-12-03

Every decision takes its stack from the configuration.md **Effective Answer** column, through the
constitution's Technology Stack table: `A02` modules Orders and Tickets, `API07.IDEM` idempotency
keys, `API07.RATE` rate limiting, `B03` *Sample HTTP client integration* (no named payment
provider), `D01`–`D07` (EF Core, PostgreSQL by default, migrations, UUID v7, soft delete for events
and **orders**, stamps, optimistic concurrency), `I02` permission policies, `I04` shared database +
`TenantId`, `SEC02` financial data with no card data stored, `SEC04` audit trail. Where
configuration leaves a choice open, the decision and the alternatives are recorded here. Numbering
continues from features 001 (R1–R22), 002 (R23–R37) and 003 (R38–R51).

---

## R52. Attendee identity, role and permissions (FR-322, FR-323, clarification Q1)

- **Decision**:
  - New role constant `attendee` in `Roles`. The credential is the same JWT as organizer users
    (`tenant_id`, `sub`, `role`, `name` claims); the organizer comes only from `tenant_id`, and the
    attendee is the `sub` claim (`ICurrentUser.UserId`). No attendee table: an attendee is known
    by `(TenantId, AttendeeId)` on their orders.
  - Three new permission constants: `orders:buy`, `orders:read`, `orders:refund`. `RolePermissions`
    gets the FR-322 table: `organizer-admin` → `orders:read`, `orders:refund`; `event-manager` →
    `orders:read`; `door-staff` → none; `attendee` → `orders:buy` only (no 001–003 permission).
    `AuthorizationSetup` already creates one policy per constant with the active-organizer
    requirement, so an attendee of a deactivated organizer gets 403 like any other user.
  - Ownership for `orders:buy` operations is applied in the query (`AttendeeId == currentUser`),
    so another attendee's order is "not found" (404), after 401 and 403 (FR-323).
- **Rationale**: Reuses the 002 identity model unchanged; tenant isolation needs no new mechanism.
  A role without organizer permissions keeps attendees out of the 001–003 operations by
  construction, and the auto-enumerating authorization matrix test proves it.
- **Alternatives considered**: A separate attendee identity scheme or token audience (two auth
  pipelines; clarification Q1 chose the same provider); an attendee table (no attributes to store
  in this feature; buyer name and email are per order, FR-301).

## R53. Routes and actions (`API-14`, `API-15`, FR-301, FR-307, FR-311, FR-318–FR-320)

- **Decision**:
  - Attendee operations live under `/api/v1/me/orders` (`orders:buy`):
    `POST /api/v1/me/orders` (place, `Idempotency-Key`, 201 + `Location`), `GET /api/v1/me/orders`,
    `GET /api/v1/me/orders/{orderId}`, `POST /api/v1/me/orders/{orderId}/pay`
    (`Idempotency-Key`, 200), `POST /api/v1/me/orders/{orderId}/cancel` (200).
  - Organizer operations live under `/api/v1/orders`: `GET /api/v1/orders` and
    `GET /api/v1/orders/{orderId}` (`orders:read`), `POST /api/v1/orders/{orderId}/refund`
    (`orders:refund`, `Idempotency-Key`, 200).
  - `pay`, `cancel` and `refund` are explicit non-CRUD actions (allowed by `API-14`). Each returns
    200 with the updated order, because a payment or refund is not a resource with its own URL in
    this feature; it is shown inside the order.
  - Two controllers: `MyOrdersController` and `OrdersController`, one `IOrderService` (attendee
    operations) and one `IOrderAdminService` (organizer operations), following research R3.
- **Rationale**: Separate prefixes give each route exactly one permission policy (constitution III:
  one policy per permission) and make "own orders only" structural instead of a branch inside a
  shared endpoint. `me` is a scope prefix, so `orders/{id}/pay` stays within two levels of nesting.
- **Alternatives considered**: One `/api/v1/orders` route serving both audiences with an OR policy
  (mixes ownership rules, needs a composite policy); `POST .../payments` and `POST .../refunds` as
  sub-resources (would need 201 + `Location` to a resource that has no GET, `API-15`).

## R54. Order aggregate and status model (FR-305–FR-307, FR-312–FR-314, FR-331, edge cases)

- **Decision**:
  - `Order` (Domain, `Entity` + `ITenantOwned` + `ISoftDeletable`) owns `OrderLine`s, `Payment`s
    and `Ticket`s. All changes go through its methods: `Order.Place(...)`, `StartPayment(...)`,
    `CompletePayment(...)`, `DeclinePayment(...)`, `MarkPaymentUnknown(...)`,
    `ResolvePayment(...)`, `Cancel(...)`, `Expire(...)`, `StartRefund(...)`,
    `CompleteRefund(...)`, `FailRefund(...)`.
  - Stored status: `awaiting_payment`, `paid`, `cancelled`, `expired`, `refunded`. The **effective
    status** adds time: an `awaiting_payment` order whose `HoldExpiresAt ≤ now` and whose
    `PaymentGraceEndsAt` is null or `≤ now` is `expired` (FR-306). `Order.EffectiveStatus(now)` is
    the Domain rule; repositories translate the same rule into SQL for filters and availability.
  - `PaymentGraceEndsAt` (nullable) is set when a payment starts, to `HoldExpiresAt +
    Orders:PaymentGraceMinutes` (default 10), and cleared when the attempt reaches a final outcome.
    While it is in the future, the tickets stay held even past the hold end (FR-314,
    clarification Q4).
  - Expiry is evaluated, not scheduled (spec Assumptions). The stored status becomes `expired`, with
    its `order.expired` audit record (actor `system`), the first time the service writes the order
    after it has effectively expired: a pay, cancel or refund attempt, or a payment resolution.
    Reads never write. Feature 005 adds a job that stores expiries; correctness does not depend on
    it.
  - A total of 0 → `Order.Place` returns the order already `paid` with tickets issued and no hold
    (`HoldExpiresAt` null) (FR-331).
- **Rationale**: One aggregate keeps every rule (status transitions, 5 declines, one payment or
  refund in flight at a time, tickets only for paid orders) in Domain, where unit tests cover them.
  Computing expiry from time avoids a timer and the window in which a stale "held" count blocks
  sales.
- **Alternatives considered**: A timer or background job that flips holds to expired (a missed or
  late run would oversell or undersell, and background work is feature 005); separate `Payment`
  and `Ticket` aggregates (the "paid ⇒ tickets issued" step must be all-or-nothing, FR-312).

## R55. Availability and "never oversell" (FR-303, FR-304, SC-301)

- **Decision**:
  - Availability is computed from order rows, not stored counters:
    `sold(tt)` = Σ line quantity of orders with stored status `paid`;
    `held(tt)` = Σ line quantity of orders `awaiting_payment` with `HoldExpiresAt > now` or
    `PaymentGraceEndsAt > now`; `available = quantity − sold − held`, clamped at 0 for display.
    One grouped query (`IOrderRepository.GetTicketCountsAsync(ticketTypeIds, now)`) serves
    purchase, the 003 quantity/currency/delete rules (FR-321) and the ticket type responses.
  - Placing an order runs in one transaction (`IUnitOfWork.ExecuteInTransactionAsync`), with locks
    in a fixed order that extends the 003 order (research R40):
    1. `events.LockAsync(eventId, shared: true)` — `FOR SHARE` on the event row (missing or
       deleted → 400 "not on sale"). It blocks 003 writers that take the event `FOR UPDATE`
       (ticket type quantity, currency, delete; event delete) but not other purchases.
    2. `ticketTypes.LockAsync(ids sorted ascending)` — `FOR UPDATE` on each ordered ticket type,
       in ID order, so two purchases of overlapping types can't deadlock.
    3. Load the event with its ticket types, compute counts with the grouped query, run
       `Order.Place(...)` (which throws `NotEnoughTicketsException` listing every short type), save,
       commit.
  - Only placing an order increases sold + held. Paying (held → sold), cancelling, expiring and
    refunding never increase it, so they need no ticket type lock: a purchase that runs at the same
    time can only see fewer tickets taken than there really are after it commits, never more.
  - A race loser waits on the lock and then sees the committed counts, so it gets exactly the
    "not enough tickets" error it would get without the race (FR-304), never 409.
  - New indexes: `ix_order_lines_ticket_type_id` and a partial index on orders
    `(event_id) WHERE status IN ('awaiting_payment','paid')` keep the grouped query cheap
    (SC-308).
- **Rationale**: One source of truth: there is no counter to drift when holds lapse without a
  write, and no clean-up job is needed for correctness. The lock order is the 003 order with one
  step added, so the 003 deadlock analysis still holds.
- **Alternatives considered**: `tickets_sold` / `tickets_held` counters on `ticket_types`
  (lapsed holds keep counting until something writes; every expiry becomes a write); event
  `FOR UPDATE` for every purchase (serializes all ticket types of one event; works but needlessly
  slower at an on-sale peak); `SERIALIZABLE` + retry (losers can run out of retries and would get
  409 or 500 instead of the required error).

## R56. Order lines keep a snapshot; ticket type deletion (FR-305, FR-321, edge cases)

- **Decision**: `OrderLine` stores `TicketTypeId` (nullable FK, `ON DELETE SET NULL`),
  `TicketTypeName` (snapshot), `UnitPrice`, `Quantity` and `LineTotal`. `Ticket` references its
  `OrderLine` (and through it the ticket type), plus `EventId` and `OrderId` for lookups. A ticket
  type with sold or held tickets can't be deleted (FR-321, 400). One that only appears on
  cancelled, expired or refunded orders can be deleted, and its lines keep their name and price.
- **Rationale**: Prices are copied at placement (edge case), and order history must survive a
  ticket type's later removal, which FR-321 still allows when nothing is sold or held. A `RESTRICT`
  FK would turn that allowed delete into a 409.
- **Alternatives considered**: `RESTRICT` and refusing deletion when any line references the type
  (contradicts FR-321, which refuses only for sold or held tickets); soft-deleting ticket types
  (`D05` says hard delete for everything except events and orders).

## R57. Idempotency keys (`API-10`, FR-308–FR-310, US2, SC-302)

- **Decision**:
  - An Api-layer `IdempotencyMiddleware`, active only on endpoints with `[Idempotent]` metadata
    (place, pay, refund), placed after `UseAuthorization()`. So 401, 403 and 429 are produced
    before it and never use up a key (edge case). It:
    1. Requires the `Idempotency-Key` header: 1–100 printable ASCII characters; missing or
       malformed → 400 ProblemDetails with an `Idempotency-Key` field error, not stored.
    2. Computes a fingerprint: SHA-256 over method, route path and the canonical JSON body
       (parsed and re-serialized without whitespace, property order kept; `paymentToken` removed, R66).
    3. **Claims** the key through `IIdempotencyStore.TryClaimAsync` in its own short statement:
       `INSERT … ON CONFLICT (tenant_id, caller_id, key) DO NOTHING` with state `in_progress` and a
       lease (`Idempotency:LeaseSeconds`, default 120, longer than the request timeout). On
       conflict it reads the row: `completed` with the same fingerprint → replay the stored status,
       body and `Location`; different fingerprint → 422; `in_progress` with a live lease → 409;
       expired (`expires_at ≤ now`) or a lapsed lease → taken over with a conditional `UPDATE`
       (the winner proceeds; a loser gets 409).
    4. Buffers the response. Exceptions are passed to the central `GlobalExceptionHandler`
       directly, so the stored body is the same ProblemDetails a client would get (one handler,
       `API-07`).
    5. **Completes** the claim with the status, body and `Location` for 2xx and 4xx responses
       except 409 (transient: in-progress conflicts and concurrent changes). Stored refusals
       include 400 "not enough tickets" (US2-2) and 402 "payment declined". For 5xx and 409 it
       **releases** the claim (deletes the row), so a retry is processed again; the payment and
       refund paths themselves make that retry safe (R59).
  - Keys are scoped to `(TenantId, CallerId)`, where the caller is the `sub` claim (FR-310, US2-6).
    Records are kept `Idempotency:RetentionHours` (default 24) after completion (FR-309). Expired
    rows are overwritten on reuse; feature 005's clean-up job will delete them in bulk (index on
    `expires_at`).
  - Defence in depth for a crash between the business commit and the claim completion (the
    lease then lapses and a retry is processed again): `orders.request_key` has an index on
    `(tenant_id, attendee_id, request_key)`, and placing an order whose key already has an order
    placed within `Idempotency:RetentionHours` returns that order; an older order with the same key
    is ignored, so after the retention period the key counts as new (spec edge case). The index is
    not unique: concurrent duplicates are already excluded by the claim, and the lookup only has to
    cover a lapsed lease (≤ `LeaseSeconds`). Payment attempts store their request key, and a pay
    retry with a key that already has an attempt continues that attempt instead of starting a new
    one. Payment and refund attempt keys stay unique per order: an order can't be paid or refunded
    again after 24 h anyway (its hold is at most 120 minutes, and a refunded order answers "already
    refunded").
  - Application interface `IIdempotencyStore` (Application/Abstractions), EF implementation in
    Infrastructure (`idempotency_records` table, tenant-owned, not exposed by the API).
- **Rationale**: Middleware sees the final response, including ProblemDetails from the central
  handler and FluentValidation 400s, which an action filter would miss. A committed claim row
  makes concurrent duplicates fail fast with 409 instead of blocking on an uncommitted insert. The
  payment path can't run in one transaction with the claim, because it must commit "payment
  started" before calling the provider (R59).
- **Alternatives considered**: An MVC action filter (exceptions reach the handler outside MVC, so
  stored refusals would be incomplete); holding a database transaction or advisory lock for the
  whole request (holds a connection during the provider call, and the payment path needs
  intermediate commits); a cache store (`INT-04` is Phase 2; the table is the seam for it);
  raw-byte fingerprints (whitespace-only differences would give 422).

## R58. Payment gateway interface and the sandbox provider (`INT-03`, FR-311, FR-316, FR-330, `B03`)

- **Decision**:
  - Application interface `IPaymentGateway` with `ChargeAsync(ChargeRequest)`,
    `GetChargeAsync(providerKey)`, `RefundAsync(RefundRequest)`, `GetRefundAsync(providerKey)`.
    Results are application types (`PaymentOutcome.Succeeded | Declined | Rejected | Unknown`,
    provider reference, decline reason). Provider errors never leave Infrastructure as HTTP
    exceptions: a 4xx "invalid token" → `Rejected`; a timeout, 5xx, network error or open circuit
    → `PaymentProviderUnavailableException` (Application), which the service turns into
    `Unknown`.
  - Amounts cross the interface as minor units (`long`) with the currency, computed from the order
    total with `CurrencyCodes` minor-unit scale (research R43).
  - **`HttpPaymentGateway`**: a typed `HttpClient` (`B03` *Sample HTTP client integration*) for a
    provider-neutral sandbox payment API documented in
    [contracts/payment-provider.md](contracts/payment-provider.md). Base URL, API key and timeouts
    come from the `Payments` options section, validated at startup; the API key is a secret (user
    secrets / `.env` locally, AWS Secrets Manager when deployed). Each mutating call sends an
    `Idempotency-Key` header equal to the payment attempt's ID (R59). The correlation ID is
    forwarded by the existing `CorrelationIdDelegatingHandler`.
  - Resilience with **Microsoft.Extensions.Http.Resilience** (`AddResilienceHandler`): total
    timeout (`Payments:TimeoutSeconds`, default 10), per-attempt timeout, **retry only for GET**
    (status lookups; `INT-03` "retry only for safe calls"), and a circuit breaker
    (`Payments:CircuitBreaker:*`). This is the `INT-03` checklist example and adds one Microsoft
    package (with its Polly dependency) to Infrastructure; the lock files are updated on purpose.
  - **`SimulatedPaymentGateway`** (Infrastructure): an in-memory provider selected by
    `Payments:Provider = Simulated`, allowed only in Development and Testing (startup validation
    refuses it elsewhere, like the development signing keys in 002). Test tokens choose its
    behaviour: `tok_sandbox_success`, `tok_sandbox_decline_insufficient_funds`,
    `tok_sandbox_decline_card_declined`, `tok_sandbox_invalid`, `tok_sandbox_slow` (answers after
    the timeout: outcome unknown, the charge does exist), `tok_sandbox_unavailable` (no charge),
    and the same idempotency semantics as the HTTP contract. Integration tests can also script
    outcomes on it directly.
  - `INT-03` verification: `HttpPaymentGatewayTests` runs the real typed client against an
    in-test fake HTTP server (a minimal Kestrel app on a random port) for success, decline,
    invalid token, 5xx, timeout, GET retry, no POST retry and the open circuit.
- **Rationale**: Configuration chose a *sample* HTTP integration, not a named provider, so the
  contract is ours and stays close to common provider APIs (token charge + idempotency key +
  lookup by key). The simulated provider lets local runs and most tests work without a network
  dependency, which FR-316 requires, while the HTTP client is proved against a real socket.
- **Alternatives considered**: A named provider SDK such as Stripe (configuration says *Sample
  HTTP client integration*; choosing one needs a configuration change first); a WireMock
  container in Docker Compose (stateless stubs can't model "look up the charge for this key"
  without scenario scripting, and it adds a dependency to every local run); hand-written Polly
  policies (the standard Microsoft handler is what the checklist names).

## R59. Payment flow, unknown outcomes and "never charge twice" (FR-311–FR-314, FR-330, US3, clarification Q4)

- **Decision**: `OrderService.PayAsync` runs three steps:
  1. **Start** (transaction 1): `events.LockAsync(shared)` then `orders.LockAsync(orderId)`
     (`FOR UPDATE`, own orders only). Store an expiry if the order has effectively expired
     (then 400 "cannot be paid", stored). If an attempt with this request key exists, continue it
     (step 2 resolves it). Otherwise `order.StartPayment(requestKey, now)`: refuses unless the
     effective status is `awaiting_payment` with the hold running (400), refuses after
     `Orders:MaxDeclinedPayments` declines (400, default 5), refuses while another attempt is
     `pending` or `unknown` (409, "a payment for this order is in progress"); adds a `Payment`
     (kind `charge`, outcome `pending`, amount = total, currency) and sets `PaymentGraceEndsAt`.
     Commit. The event lock serializes this with an event delete (R62).
  2. **Call the provider** outside any transaction: `ChargeAsync` with the attempt ID as the
     provider idempotency key and the one-time token (never stored or logged).
  3. **Finish** (transaction 2): `orders.LockAsync(orderId)`, then by outcome:
     - `Succeeded` → `order.CompletePayment(reference, now)`: status `paid`, payment `succeeded`,
       one `Ticket` per admission, grace cleared, `order.paid` audit record. Valid even after the
       hold end, because the grace period held the tickets (FR-312, US3-5).
     - `Succeeded` but the order is effectively expired at `now` (the grace period ended while
       the call ran, for example after long lock waits) → `order.ReverseLateCharge(...)` as in
       "Late confirmation" below: the order stays `expired`, no tickets are issued, and the
       reversal is sent to the provider at once, after transaction 2 → 400 on `orderId`
       "This order expired before the payment completed; the charge is being refunded."
       (stored by idempotency).
     - `Declined` → payment `declined` with the reason, decline count + 1, grace cleared, hold
       unchanged → 402 `payment-declined` with `declineReason` (stored by idempotency).
     - `Rejected` (invalid, expired or used token) → payment `failed`, not counted as a decline,
       grace cleared → 400 with a `paymentToken` field error (FR-330).
     - `Unknown` (timeout, 5xx, open circuit) → payment `unknown`, grace kept → 503
       `payment-unavailable` with `Retry-After` (not stored; FR-314).
  - **Resolving an unknown attempt** (`ResolvePendingPaymentAsync`): run before any pay, cancel or
    refund attempt on the order and on attendee and organizer `GET` of one order, when the order has
    a `pending` attempt older than `Orders:StalePaymentSeconds` (which must exceed the provider
    timeout) or an `unknown` attempt. Refunds and reversals are resolved the same way
    (data-model.md "Resolution"). For a charge it calls
    `GetChargeAsync(attemptId)`: charge found and succeeded → complete as above; charge found and
    declined → as declined; no charge → mark the attempt `failed` ("no charge") and clear the
    grace, so the hold rules apply again (the order may already be expired); provider still
    unreachable → leave it (the GET still answers, showing payment outcome `unknown`).
  - A pay retry after 503 with the **same** key continues the same attempt: it resolves first and,
    if the provider confirms no charge and the hold still runs, restarts that attempt
    (`Order.RestartPayment`, data-model.md) and charges again with the **same** provider
    idempotency key, so the provider can't create a second charge. A new key while an
    attempt is unknown gets 409 until it is resolved.
  - **Late confirmation**: if the grace period ended (order effectively expired) and a later
    lookup finds that the charge did succeed, the order stays `expired` (its tickets may have been
    sold again), the attempt is recorded as `succeeded`, and the service immediately requests a
    full refund of that charge through the provider (a `refund` payment row with
    `ChargePaymentId` and no request key, actor `system`). The `order.charge-reversed` audit record
    is written when the provider confirms the reversal (`CompleteReversal`). A reversal that is
    unknown, declined or not found is resolved, retried or restarted on the next resolution
    until it succeeds. This is the only automatic refund.
- **Rationale**: Committing "payment started" before the call means a crash or timeout can never
  lose track of a possible charge, and the grace period keeps the tickets while the outcome is
  unknown. Using the attempt ID as the provider's idempotency key is what makes retries safe
  without trusting the network. Holding no transaction during the call keeps lock times short at
  an on-sale peak.
- **Alternatives considered**: Calling the provider inside the transaction (holds row locks and a
  connection for up to the provider timeout); a fresh provider key per retry (a retry after a
  timeout could charge twice); leaving a late-confirmed charge on an expired order for manual
  handling (money taken with no tickets; the spec forbids "charged without tickets" in SC-303's
  spirit). The late-confirmation reversal was a planning decision beyond the spec; it was
  accepted on 2026-12-03 and is now in FR-314 and FR-325.

## R60. Refunds (FR-320, US5-2, US5-3, US5-7, clarification Q6)

- **Decision**: `OrderAdminService.RefundAsync` mirrors R59:
  1. Transaction 1: `orders.LockAsync(orderId)` (tenant-wide, `orders:refund`). Resolve an `unknown`
     or stale `pending` refund first (data-model.md "Resolution"). If a refund attempt with this
     request key was found missing (`no refund`), restart it with `RestartRefund` and the same
     provider key. Otherwise `order.StartRefund(requestKey, now)`: `refunded` → 400 "already
     refunded"; not `paid` → 400 "only paid orders can be refunded"; a refund `pending` → 409.
     Adds a `Payment` (kind `refund`, outcome `pending`, amount = total). Commit.
  2. Provider `RefundAsync` with the refund attempt ID as idempotency key and the charge's provider
     reference. A 0-total order skips the call (FR-331).
  3. Transaction 2: `Succeeded` → `order.CompleteRefund(...)`: status `refunded`, every ticket
     `void`, payment `succeeded`, `order.refunded` audit record with amount, currency, actor and
     correlation ID; the tickets count as available because the order is no longer `paid`.
     `Declined` → payment `declined`, order unchanged → 502 `refund-declined` (not stored, so the
     organizer can retry). `Unknown` → payment `unknown` → 503 (not stored).
  - A retry with the same key after a declined refund adds a new attempt with a new provider key:
    the unique index `(order_id, kind, request_key)` leaves out `declined` rows, so the retry is not
    turned into a 409 by the constraint.
  - Two administrators at once: the second waits on the order lock, then sees the `pending` refund
    and gets 409, or after completion sees `refunded` and gets 400 (US5-7). The provider is asked
    for a new refund only when no earlier refund attempt is `pending`, `unknown` or `succeeded`,
    so it records at most one successful refund per order.
- **Rationale**: Same safety argument as payment; the order row lock plus the attempt state is
  the "one refund in progress" rule from clarification Q6.
- **Alternatives considered**: A provider key fixed per order (`refund-{orderId}`) (a declined
  refund would be replayed by the provider forever); refund in one transaction with the provider
  call (long locks).

## R61. Tickets and ticket codes (FR-317, edge cases)

- **Decision**: One `Ticket` per admission, created by `Order.CompletePayment` (or by `Place` for a
  0-total order). `Code` = 16 random bytes from `RandomNumberGenerator`, written as 26 characters
  of Crockford Base32 (no padding), behind an Application `ITicketCodeGenerator` so Domain stays
  free of crypto calls and tests can be deterministic. Unique index on `code` across the whole
  table (all tenants). Status `valid` or `void`. The code carries no meaning: a later lookup by
  code (feature 006) finds the ticket, its order, type and event.
- **Rationale**: 128 random bits are unguessable and contain no personal data; Base32 is
  QR-friendly (feature 009) and readable at the door. A global unique index guarantees uniqueness;
  a collision (practically impossible) surfaces as a constraint violation and the transaction is
  retried once.
- **Alternatives considered**: Signed tokens that embed IDs (longer QR codes, key management, and
  IDs leak structure); the ticket's UUID v7 (time-ordered, so partly guessable).

## R62. Rules on sold tickets for ticket types and events (FR-321, US5-4, US5-5)

- **Decision**: The 003 write paths already lock the event `FOR UPDATE` (research R40). Inside that
  lock, `TicketTypeService` now loads `GetTicketCountsAsync` for the ticket type and passes
  `soldOrHeld` into `Event.UpdateTicketType` / `RemoveTicketType`, which refuse a quantity below it,
  a currency change or a delete when it is above 0 (400, "tickets have been sold"). Raising the
  quantity, renaming and price changes stay allowed. `EventService.DeleteAsync` now takes the event
  `FOR UPDATE`, then counts paid, non-refunded orders **and** orders with a payment `pending` or
  `unknown`; any → 409 "the event has sold tickets". An awaiting-payment order of a deleted event
  can no longer be paid (400 "cannot be paid", the event is not on sale).
- **Rationale**: Purchases take the event `FOR SHARE` (R55) and payment starts take it too (R59), so
  the event `FOR UPDATE` in these paths sees a stable sold + held count. Counting in-flight
  payments closes the window in which a payment would complete for an event deleted a moment
  before. The 001 versioned soft-delete retry loop stays, now inside the lock.
- **Alternatives considered**: Allowing deletion with in-flight payments (paid order on a deleted
  event); refusing event deletion while any order is merely held (stricter than FR-321). This
  decision went beyond the spec's first wording; it was accepted on 2026-12-03 and is now in
  FR-311 and FR-321.

## R63. Order lists, filters and sorting (`API-09`, FR-318, FR-319, SC-308)

- **Decision**:
  - Attendee list: own orders only, newest first (`created_at desc, id desc`), offset paging 20/100.
    No filters (FR-318 names none); any query parameter other than `page`/`pageSize` → 400 through
    the existing `[AllowedQueryParameters]` attribute.
  - Organizer list: filters `eventId`, `ticketTypeId` (`EXISTS` over lines), `status` (effective
    status, translated to SQL with the injected `now`), `buyerEmail` (exact, case-insensitive,
    against a stored lower-cased column), `placedFrom` / `placedTo` (half-open range on
    `created_at`); sort `placedAt` (default, descending) or `total`, `asc`/`desc`, tie-break `id`
    in the same direction. Unknown fields → 400.
  - Indexes: `(tenant_id, created_at desc, id desc)`, `(tenant_id, attendee_id, created_at desc,
    id desc)`, `(tenant_id, event_id)`, `(tenant_id, buyer_email_normalized)`.
  - List items are a summary (no tickets, no payments); one order's detail has lines, payments and
    tickets.
- **Rationale**: Same conventions as events, venues and ticket types (`API-09`). The indexes cover
  the default sorts and the common filters for SC-308 with 10 000 orders.
- **Alternatives considered**: Cursor paging (`API08` keeps cursor for the public feed and check-in
  history; these are admin and account lists).

## R64. Audit records for orders (FR-325, `SEC-07`, SC-307)

- **Decision**: `Order` is **not** `IAuditable` (the generic interceptor diff would record buyer
  email changes and `order.created`/`order.updated` with internal fields). Instead it implements a
  new Domain interface `IRecordsAuditEvents`: domain methods add `PendingAuditEntry(verb,
  changes, bySystem)` items, and the existing `AuditTrailInterceptor` also drains these into
  `AuditRecord`s in the same save. Actions: `order.placed`, `order.paid`, `order.cancelled`,
  `order.expired` (actor `system`), `order.refunded`, `order.charge-reversed` (actor `system`).
  Changes hold `status` (old → new), `total`, `currency`, `ticketCount`, and for payments and
  refunds `amount` and the provider reference, never the buyer's name or email, the token or card
  data. A 0-total order writes `order.placed` and `order.paid` in one save (FR-331).
- **Rationale**: Keeps the one audit mechanism (same transaction, append-only, stamped like any
  insert) while letting the domain name the business action. The actor for expiry and reversal is
  `system`, as FR-325 requires.
- **Alternatives considered**: Writing `AuditRecord`s from the service (a second code path that
  could forget the transaction); making `Order` `IAuditable` and masking fields (still emits
  meaningless `order.updated` records for declines and grace changes).

## R65. Rate limit for purchase and payment (FR-324, `API-11`)

- **Decision**: A named rate limiter policy `purchase` (fixed window, partitioned by
  `user:<sub>`), configured under `RateLimiting:Purchase` (default 10 per 60 s), applied with
  `[EnableRateLimiting("purchase")]` to place and pay. The global limiter still applies. The
  rejection uses the existing 429 + `Retry-After` writer, so a rate-limited request never reaches
  the idempotency middleware.
- **Rationale**: Built-in ASP.NET Core rate limiting, as in 002 (research R32); a named policy adds
  the stricter limit only where FR-324 asks.
- **Alternatives considered**: A per-tenant limit (FR-324 says per caller).

## R66. Personal and payment data (FR-315, FR-328, `SEC-05`, SC-304)

- **Decision**: Buyer name and email are stored on the order (email also lower-cased for the
  filter) and returned only to the order's attendee and to organizer users of the same tenant.
  `LoggingMaskOptions` gains `buyerName`, `buyerEmail` and `paymentToken`; request and response
  bodies stay unlogged. The payment token is passed through to the provider and never stored, put
  in an audit record, an idempotency fingerprint (the fingerprint is a hash, but the token is
  removed from the canonical body before hashing anyway, so a retried request with a fresh token
  still matches) or an exception message. Stored idempotency responses can contain the buyer's
  email; they are tenant- and caller-scoped and deleted after 24 h. SC-304 is checked by a test
  that scans every table's text columns and the captured logs for the sandbox card numbers and
  tokens after the run.
- **Rationale**: The service never sees card data at all (tokens only, clarification Q2), so
  "no card data" is enforced by contract; masking covers accidental logging of the token and
  personal fields.
- **Alternatives considered**: Encrypting buyer fields at rest (not required by configuration;
  can be added later in Infrastructure without contract changes).

  *Note on the fingerprint*: excluding `paymentToken` means "same body" for payment is "same order,
  same everything except the one-time token". A retry after a dropped connection with a newly
  issued token is then treated as the same request, which is what the attendee intends.

## R67. Migration, sample data, testing and documentation (FR-326, FR-327, FR-329, `DAT-03`, `DAT-06`, `TST-*`, `DEL-05`)

- **Decision**:
  - One additive migration `AddOrdersAndPayments`: tables `orders` (soft delete columns, check
    constraints on status and totals), `order_lines`, `payments`, `tickets` (unique `code`),
    `idempotency_records` (unique `(tenant_id, caller_id, key)`, index on `expires_at`); all with
    `tenant_id`, stamps and `version`. No change to existing columns.
  - Sample data (Development and Testing only): two sample attendees per sample organizer and, for
    the sample events, one order in each stored status (awaiting payment with a hold set from the
    seed time, paid with tickets, cancelled, expired, refunded with void tickets), plus a 0-total
    paid order when a free ticket type exists. Idempotent by the orders' request keys
    (`seed-<n>`), skipped when the event or ticket type no longer fits.
  - Tests (research R50 style): unit tests for the `Order` aggregate (every transition, totals,
    effective status, decline limit, refund rules), the code generator, the Application services
    with NSubstitute (`IPaymentGateway`, repositories); integration tests per endpoint; the
    authorization matrix gains the 8 operations; `PurchaseConcurrencyTests` (SC-301: 200 parallel
    attempts for the last 50 tickets, 50 repetitions); `IdempotencyTests` (replay, refusal replay,
    422, concurrent 409, cross-caller, expiry with `FakeTimeProvider`, no key use on 401/403/429);
    `PaymentFlowTests` (success, decline, 5 declines, invalid token, slow, unavailable, retry with
    same key → one charge, completion after hold end, late confirmation reversal);
    `RefundTests` (including two admins at once → one provider refund); `HttpPaymentGatewayTests`
    (`INT-03`); `SensitiveDataScanTests` (SC-304); `OrdersPerformanceTests` (SC-308,
    `Category=Performance`).
  - Docs: ADR 0017 (idempotency keys), ADR 0018 (holds, availability and lock order), ADR 0019
    (payment gateway and unknown outcomes); README (roles, permissions, routes, `Payments`,
    `Orders`, `Idempotency`, `RateLimiting:Purchase` settings, test tokens); `docs/architecture.md`
    (Orders module, payment sequence); compliance report (`API-10` and `INT-03` to Pass, the 422
    shape of `API-06`).
- **Rationale**: Same delivery shape as 003; `API-10` and `INT-03` become Pass because their How to
  verify steps are covered by these tests.
- **Alternatives considered**: Splitting the migration per table (one feature, one additive
  migration, as in 002 and 003).
