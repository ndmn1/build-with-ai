# Data Model: Orders and Ticket Purchase

**Feature**: 004-orders-purchase | **Date**: 2026-12-03

All new entities derive from `Entity` (UUID v7 `Id`, `Version`, `CreatedAt/By`, `UpdatedAt/By`;
`D04`, `D06`, `D07`) and are `ITenantOwned`, so the 002 tenant filter and tenant stamping apply.
`TenantId` never appears in a request or response. Column names are snake_case (EFCore.NamingConventions).
Money is `numeric` with the currency's scale (research R43); amounts sent to the payment provider
are minor units.

## Order (aggregate root) — table `orders`

`Entity`, `ITenantOwned`, `ISoftDeletable` (`D05`: orders are soft-deleted; no delete operation in
this feature, FR-326), `IRecordsAuditEvents` (research R64). Not `IAuditable`.

| Field | Type | Rules |
|---|---|---|
| `TenantId` | uuid | from the token; FK `organizers` |
| `EventId` | uuid | FK `events` (`RESTRICT`); all lines belong to this event |
| `AttendeeId` | text(100) | the `sub` claim of the buyer; required |
| `BuyerName` | text(200) | 1–200 characters after trimming (FR-301); personal data |
| `BuyerEmail` | text(254) | valid email address; personal data |
| `BuyerEmailNormalized` | text(254) | lower-cased `BuyerEmail`, for the organizer filter (R63) |
| `Status` | text(20) | `awaiting_payment` · `paid` · `cancelled` · `expired` · `refunded` (check constraint) |
| `Currency` | char(3) | the event's currency (one per event, feature 003) |
| `Total` | numeric | Σ `LineTotal`, ≥ 0 |
| `TicketCount` | int | Σ `Quantity`, 1–`Orders:MaxTicketsPerOrder` |
| `HoldExpiresAt` | timestamptz? | placement time + `Orders:HoldMinutes`; null for a 0-total order |
| `PaymentGraceEndsAt` | timestamptz? | set while a charge is `pending`/`unknown`: `HoldExpiresAt + Orders:PaymentGraceMinutes` (R54, R59) |
| `DeclinedPaymentCount` | int | ≥ 0; at `Orders:MaxDeclinedPayments` further payments are refused |
| `RequestKey` | text(100) | the `Idempotency-Key` it was placed with; non-unique index `(tenant_id, attendee_id, request_key)`; an order is found by its key only while `PlacedAt` > now − `Idempotency:RetentionHours` (R57) |
| `PlacedAt` | timestamptz | = `CreatedAt`; exposed as `placedAt` |
| `PaidAt`, `CancelledAt`, `ExpiredAt`, `RefundedAt` | timestamptz? | set by the matching transition |
| `IsDeleted`, `DeletedAt`, `DeletedBy` | | soft delete (never set in this feature) |

**Effective status** (`Order.EffectiveStatus(now)`, mirrored in SQL by the repositories):

```text
if Status == awaiting_payment
   and HoldExpiresAt <= now
   and (PaymentGraceEndsAt is null or PaymentGraceEndsAt <= now)  → expired
else                                                               → Status
```

**Holds tickets** when effective status is `awaiting_payment` (hold running, or grace running).
**Sells tickets** when `Status == paid`.

### State transitions

```text
                 Place (total > 0)                       Place (total = 0)
                       │                                        │
                       ▼                                        ▼
               ┌──────────────────┐  CompletePayment      ┌──────────┐  CompleteRefund  ┌──────────┐
               │ awaiting_payment │ ────────────────────▶ │   paid   │ ───────────────▶ │ refunded │
               └──────────────────┘                       └──────────┘                  └──────────┘
                 │            │
         Cancel  │            │ hold (and grace) ended  → effective "expired"; stored by Expire()
                 ▼            ▼
          ┌───────────┐  ┌─────────┐
          │ cancelled │  │ expired │   (late-confirmed charge → stays expired, charge reversed, R59)
          └───────────┘  └─────────┘
```

| Method | Allowed when | Effect | Errors |
|---|---|---|---|
| `Place(event, lines, buyer, requestKey, counts, now, codes)` | every type on sale (FR-302); quantities available (FR-303); 1–10 lines, distinct types, qty ≥ 1, Σ ≤ max (FR-301) | prices copied; total; `awaiting_payment` + hold, or `paid` + tickets when total = 0; audit `placed` (+ `paid`) | `DomainValidationException` per field; `NotEnoughTicketsException` (all short types) |
| `StartPayment(requestKey, now)` | effective `awaiting_payment` with `HoldExpiresAt > now`; declines < max; no `pending`/`unknown` charge | adds `Payment(charge, pending)`; sets `PaymentGraceEndsAt` | 400 "cannot be paid"; 400 "too many declined payments"; `DomainConflictException` (409) "payment in progress" |
| `CompletePayment(attemptId, providerRef, now, codes)` | attempt `pending`/`unknown`, **effective** status `awaiting_payment` at `now` (hold or grace still running) | `paid`, `PaidAt`, tickets issued, grace cleared, audit `paid` | `InvalidOperationException` when the order is effectively expired (callers use `ReverseLateCharge` instead; no tickets are ever issued after the grace end) |
| `DeclinePayment(attemptId, reason, now)` | attempt `pending`/`unknown` | attempt `declined`; `DeclinedPaymentCount + 1`; grace cleared | — |
| `RejectPayment(attemptId, reason, now)` | attempt `pending`/`unknown` | attempt `failed` (invalid token or "no charge"); grace cleared | — |
| `MarkPaymentUnknown(attemptId, now)` | attempt `pending` | attempt `unknown`; grace kept | — |
| `RestartPayment(attemptId, now)` | attempt `failed` with reason `no charge` (lookup found nothing), same request key; effective `awaiting_payment` with `HoldExpiresAt > now`; no other `pending`/`unknown` charge | attempt back to `pending`, `AttemptedAt = now`, `CompletedAt` and reason cleared, `ProviderKey` unchanged; sets `PaymentGraceEndsAt` | 400 "cannot be paid" (hold ended) |
| `ReverseLateCharge(attemptId, providerRef, now)` | effective `expired`, charge confirmed `succeeded` late, by a lookup or by the charge call itself (pay step 3) | charge `succeeded`; adds `Payment(refund, pending, ChargePaymentId)` with no request key (a reversal) | — |
| `CompleteReversal(attemptId, providerRef, now)` | reversal attempt (`ChargePaymentId` set, order `expired`) `pending`/`unknown` | attempt `succeeded`; order and tickets unchanged; audit `charge-reversed` (system) | — |
| `FailReversal(attemptId, reason, now)` | reversal attempt `pending`/`unknown` | attempt `declined`; the next resolution adds a new reversal attempt | — |
| `Cancel(now)` | effective `awaiting_payment` and no `pending`/`unknown` charge | `cancelled`, `CancelledAt`, grace cleared; audit `cancelled` | 400 "only orders awaiting payment can be cancelled"; 409 "payment in progress" |
| `Expire(now)` | effective `expired`, stored `awaiting_payment` | `expired`, `ExpiredAt = HoldExpiresAt` (or grace end); audit `expired` (system) | — |
| `StartRefund(requestKey, now)` | `paid`; no refund `pending`/`unknown`/`succeeded` | adds `Payment(refund, pending)` | 400 "already refunded"; 400 "only paid orders can be refunded"; 409 "refund in progress" |
| `MarkRefundUnknown(attemptId, now)` | refund or reversal attempt `pending` | attempt `unknown` | — |
| `RestartRefund(attemptId, now)` | refund attempt `failed` with reason `no refund` (lookup found nothing), retried with the same request key on a `paid` order, or a reversal attempt on an `expired` order; no other `pending`/`unknown` refund | attempt back to `pending`, `AttemptedAt = now`, `CompletedAt` and reason cleared, `ProviderKey` unchanged | — |
| `CompleteRefund(attemptId, providerRef, now)` | refund attempt `pending`/`unknown` of a `paid` order | `refunded`, `RefundedAt`, every ticket `void`; audit `refunded` | — |
| `FailRefund(attemptId, reason, now)` | refund attempt `pending`/`unknown` of a `paid` order | attempt `declined`; order unchanged | — |

**Resolution** (`ResolvePendingPaymentAsync`, research R59, R60). It runs before pay, cancel and
refund and on both single-order `GET`s, and handles every attempt that is `unknown`, or `pending`
with `AttemptedAt` < now − `Orders:StalePaymentSeconds`: charges, refunds and reversals, also on
`expired` orders. It looks the attempt up by its `ProviderKey`:

| Lookup result | Charge | Refund | Reversal |
|---|---|---|---|
| `succeeded` | `CompletePayment`, or `ReverseLateCharge` when the order is effectively expired | `CompleteRefund` | `CompleteReversal` |
| `declined` | `DeclinePayment` | `FailRefund` | `FailReversal`, then a new reversal attempt |
| not found | attempt `failed`, reason `no charge`, grace cleared | attempt `failed`, reason `no refund` (a retry with the same key then uses `RestartRefund`) | attempt `failed`, reason `no refund`, then `RestartRefund` with the same `ProviderKey` and the call is made again |
| unreachable | left as is | left as is | left as is |

A new reversal attempt (after `ReverseLateCharge` or `FailReversal`) is sent to the provider at
once in the same resolution, outside any transaction. Feature 005's worker calls the same method
for orders nobody opens.

## OrderLine — table `order_lines`

| Field | Type | Rules |
|---|---|---|
| `TenantId`, `OrderId` | uuid | FK `orders` (`CASCADE` is never exercised: orders are soft-deleted) |
| `TicketTypeId` | uuid? | FK `ticket_types` `ON DELETE SET NULL` (R56) |
| `TicketTypeName` | text(100) | snapshot at placement |
| `UnitPrice` | numeric | snapshot at placement, ≥ 0 |
| `Quantity` | int | ≥ 1 |
| `LineTotal` | numeric | `UnitPrice × Quantity` |

Unique `(order_id, ticket_type_id)`. Index `ix_order_lines_ticket_type_id`.

## Payment — table `payments`

One row per charge or refund attempt (FR-315). Never card data, never the token.

| Field | Type | Rules |
|---|---|---|
| `TenantId`, `OrderId` | uuid | FK `orders` |
| `Kind` | text(10) | `charge` · `refund` |
| `Outcome` | text(10) | `pending` (in flight; shown to clients as `pending`) · `succeeded` · `declined` · `failed` · `unknown` |
| `Amount` | numeric | = order total |
| `Currency` | char(3) | = order currency |
| `ProviderReference` | text(100)? | provider's charge or refund ID once known |
| `ProviderKey` | text(100) | idempotency key sent to the provider = this row's `Id` (R59) |
| `RequestKey` | text(100)? | the caller's `Idempotency-Key` (charges and refunds) |
| `DeclineReason` | text(200)? | provider's reason in plain words, cut to 200 characters by the gateway; `no charge` / `no refund` are the fixed reasons set when a lookup finds nothing (used by `RestartPayment` / `RestartRefund`) |
| `AttemptedAt`, `CompletedAt` | timestamptz / timestamptz? | |
| `ChargePaymentId` | uuid? | for a refund: the charge it reverses |

Unique `(order_id, kind, request_key)` where `request_key` is not null and `outcome <> 'declined'`.
After a declined refund (502, key released), a retry with the same key adds a new attempt with a
new provider key; a declined charge is replayed as the stored 402, so it never reaches a new row.
Index `(order_id)`.

## Ticket — table `tickets`

| Field | Type | Rules |
|---|---|---|
| `TenantId`, `OrderId`, `EventId` | uuid | FKs |
| `OrderLineId` | uuid | FK `order_lines`; gives the ticket type (R56) |
| `Code` | text(26) | Crockford Base32 of 128 random bits; **unique across all tenants** (R61) |
| `Status` | text(10) | `valid` · `void` |

Index `(tenant_id, event_id)` for feature 006.

## IdempotencyRecord — table `idempotency_records` (Infrastructure only)

Not a Domain entity and not exposed by the API. It derives from the Domain `Entity` base (UUID v7
`Id`, `Version`, `CreatedAt/By`, `UpdatedAt/By`; `D04`, `D06`, `D07`), like `AuditRecord`, and is
tenant-owned through `tenant_id` with the named tenant filter. The claim and takeover are raw SQL,
so they write `id` (`Guid.CreateVersion7()`), `version`, `created_*` and `updated_*` themselves:
the claim inserts version 1 with the caller as actor, and a takeover or completion increments
`version` and sets `updated_*`.

| Field | Type | Rules |
|---|---|---|
| `Id` | uuid | UUID v7, primary key |
| `TenantId` | uuid | |
| `CallerId` | text(100) | `sub` claim |
| `Key` | text(100) | 1–100 printable ASCII |
| `Fingerprint` | bytea(32) | SHA-256 of method + path + canonical body without `paymentToken` (R57, R66) |
| `State` | text(12) | `in_progress` · `completed` |
| `LeaseExpiresAt` | timestamptz | claim + `Idempotency:LeaseSeconds` |
| `ResponseStatus` | int? | |
| `ResponseBody` | text? | the exact JSON body sent |
| `ResponseLocation` | text(500)? | `Location` header, if any |
| `ExpiresAt` | timestamptz | completion + `Idempotency:RetentionHours` |

Unique `(tenant_id, caller_id, key)`; index `expires_at`. In this feature an expired row is only
reused by a takeover and never deleted; feature 005 adds the purge job that uses the `expires_at`
index.

**Stored response bodies and personal data (FR-328, T133).** `ResponseBody` is the exact response that is replayed, so a
stored place or pay response holds the order as the attendee saw it, including the buyer's name and email. This is kept on
purpose: a replay must be byte-identical (FR-309), and the buyer data is the attendee's own. It is contained by three rules:
a row is only ever returned to the caller and organizer whose `(tenant_id, caller_id, key)` created it (another attendee
or organizer with the same key gets a new request), the row expires after `Idempotency:RetentionHours` (24 hours) and is
purged by feature 005, and no log line or audit record holds the body (SC-304 tests scan both). `Fingerprint` is a hash, so
the request body is not stored at all.

## Check constraints

Names follow the 003 pattern `ck_<table>_<column>_<rule>`.

| Name | Expression |
|---|---|
| `ck_orders_status_values` | `status IN ('awaiting_payment','paid','cancelled','expired','refunded')` |
| `ck_orders_total_range` | `total >= 0` |
| `ck_orders_ticket_count_range` | `ticket_count >= 1` (the upper limit is configurable and is enforced in Domain and Api) |
| `ck_orders_declined_payment_count_range` | `declined_payment_count >= 0` |
| `ck_orders_hold` | `(total = 0) = (hold_expires_at IS NULL)` |
| `ck_order_lines_quantity_range` | `quantity >= 1` |
| `ck_order_lines_unit_price_range` | `unit_price >= 0` |
| `ck_order_lines_line_total` | `line_total = unit_price * quantity` |
| `ck_payments_kind_values` | `kind IN ('charge','refund')` |
| `ck_payments_outcome_values` | `outcome IN ('pending','succeeded','declined','failed','unknown')` |
| `ck_payments_amount_range` | `amount >= 0` |
| `ck_tickets_status_values` | `status IN ('valid','void')` |
| `ck_idempotency_records_state_values` | `state IN ('in_progress','completed')` |

## Changes to existing entities

- **TicketType** (feature 003): no new column. Responses gain `ticketsSold`, `ticketsHeld` and
  `ticketsAvailable`, computed by `IOrderRepository.GetTicketCountsAsync` (R55).
  `Event.UpdateTicketType` / `RemoveTicketType` take `soldOrHeld` and refuse a quantity below it,
  a currency change or a delete when it is above 0 (FR-321).
- **Event**: no new column. Delete refuses with 409 when paid, non-refunded orders or in-flight
  payments exist (R62).
- **Roles / Permissions / RolePermissions**: `attendee`; `orders:buy`, `orders:read`,
  `orders:refund` (R52).
- **AuditRecord**: new item type `order`; actions listed in R64.

## Validation summary

| Rule | Api validator (FluentValidation) | Domain |
|---|---|---|
| `Idempotency-Key` 1–100 printable ASCII | middleware | — |
| `eventId` required; 1–10 `lines`; distinct `ticketTypeId`; `quantity` ≥ 1; Σ quantity ≤ max | ✓ | ✓ |
| `buyerName` 1–200 trimmed; `buyerEmail` valid, ≤ 254 | ✓ | ✓ |
| ticket type belongs to the event, on sale, event not ended or deleted | — | ✓ (400 naming the type) |
| quantities available | — | ✓ (400 `not-enough-tickets`) |
| `paymentToken` 1–200 characters | ✓ | — (provider decides validity) |
| list filters and sorts allow-listed | ✓ | — |

## Abstractions (Application)

| Interface | Purpose | Implementation |
|---|---|---|
| `IOrderRepository` | `IRepository<Order>` + `LockAsync(id, attendeeId?)`, `GetForChangeAsync`, `GetDetailAsync`, `SearchAsync` (attendee / organizer queries), `GetTicketCountsAsync(ticketTypeIds, now)`, `CountBlockingEventDeleteAsync(eventId)`, `FindByRequestKeyAsync` | `OrderRepository` (EF + raw lock SQL naming `tenant_id`) |
| `ITicketTypeRepository` | + `LockAsync(ids)` (`FOR UPDATE`, ID order) | `TicketTypeRepository` |
| `IEventRepository` | `LockAsync(id, shared)` gains the `FOR SHARE` mode | `EventRepository` |
| `IIdempotencyStore` | `TryClaimAsync`, `CompleteAsync`, `ReleaseAsync` | `EfIdempotencyStore` |
| `IPaymentGateway` | `ChargeAsync`, `GetChargeAsync`, `RefundAsync`, `GetRefundAsync` | `HttpPaymentGateway`, `SimulatedPaymentGateway` |
| `ITicketCodeGenerator` | 128-bit Base32 codes | `RandomTicketCodeGenerator` |

## Configuration (typed options, validated at startup — `CB-04`)

| Section / key | Default | Rules |
|---|---|---|
| `Orders:HoldMinutes` | 15 | 1–120 |
| `Orders:PaymentGraceMinutes` | 10 | 1–60 |
| `Orders:MaxTicketsPerOrder` | 10 | 1–100 |
| `Orders:MaxDeclinedPayments` | 5 | 1–20 |
| `Orders:StalePaymentSeconds` | 60 | 1–600 and > `Payments:TimeoutSeconds` |
| `Idempotency:RetentionHours` | 24 | 1–168 |
| `Idempotency:LeaseSeconds` | 120 | 1–3600 and > `RequestLimits:TimeoutSeconds` + 2 × `Payments:TimeoutSeconds` (a request makes at most two provider calls, which don't stop on request abort) |
| `RateLimiting:Purchase:PermitLimit` / `WindowSeconds` | 10 / 60 | ≥ 1 |
| `Payments:Provider` | `Simulated` in Development/Testing; required elsewhere | `Http` or `Simulated`; `Simulated` refused outside Development and Testing |
| `Payments:BaseUrl` | — | absolute HTTPS URL when `Http` (HTTP allowed in Development) |
| `Payments:ApiKey` | — | **secret**; required when `Http`; user secrets / `.env` / Secrets Manager |
| `Payments:TimeoutSeconds` | 10 | 1–30 and < `RequestLimits:TimeoutSeconds` |
| `Payments:CircuitBreaker:FailureRatio` / `BreakDurationSeconds` | 0.5 / 30 | |

## Sample data (FR-329, `DAT-06`)

Development and Testing only, idempotent by `RequestKey` = `seed-<n>` per sample attendee (the
seeder looks the key up without the retention window, so a re-run after 24 h adds nothing)
(`seed-attendee-1`, `seed-attendee-2`). For each sample event with ticket types: one order
`awaiting_payment` (hold from seed time), `paid` (with tickets and a `succeeded` charge), `cancelled`,
`expired` (stored), `refunded` (void tickets, `succeeded` charge and refund); a 0-total `paid` order
when the event has a free ticket type. An order is skipped when its event has ended or been
deleted or its ticket type no longer has enough tickets, so a re-run never fails.
