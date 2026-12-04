# 0018. Order holds, computed availability and the extended lock order

- Status: Accepted
- Date: 2026-12-04
- Feature: 004-orders-purchase
- Related: R54, R55, R56, R62, R63; DAT-01, DAT-04; FR-303, FR-304, FR-306, FR-321; SC-301; ADR 0015

## Context

An order holds its tickets while it awaits payment, and the service must never sell more tickets than a ticket type
offers, however many attendees race for the last ones. The loser of a race must get the "not enough tickets" 400
(never 409 or 500).

## Decision

- Availability is computed from order rows, not stored counters. `sold` = admissions of `paid` orders. `held` =
  admissions of orders awaiting payment whose hold (or payment grace period) still runs. `available = quantity − sold −
  held`, clamped between 0 and the quantity. One grouped query (`GetTicketCountsAsync`) serves purchase, the FR-321
  rules and the ticket type responses.
- Expiry is evaluated from time (`Order.EffectiveStatus`), never by a timer: an order awaiting payment whose hold and
  grace period have ended is `expired` everywhere at once, and the first write to it stores `expired` with a `system`
  audit record. Reads never write.
- A purchase runs in one transaction: event `FOR SHARE` → the ordered ticket types `FOR UPDATE` in ID order → load → count →
  `Order.Place` → save. Only placing an order raises sold + held, so paying, cancelling, expiring and refunding take no
  ticket type lock. The lock order extends ADR 0015: event → venue → ticket types (ID order) → order. Event writes of 003 and
  event delete take the event `FOR UPDATE`, which waits for purchases and payment starts (they take it `FOR SHARE`).
- An order line keeps a snapshot of the ticket type's name and price and a nullable reference (`ON DELETE SET NULL`), so
  a ticket type with no sold or held tickets can still be deleted (FR-321). Deleting an event is refused with 409 while it
  has paid orders or a payment in flight; its awaiting orders can't be paid afterwards.

## Alternatives considered

- Counters on `ticket_types`: lapsed holds keep counting until something writes, and every expiry becomes a write.
- The event `FOR UPDATE` for every purchase: it works but serializes all ticket types of one event at an on-sale peak.
- `SERIALIZABLE` with retries: losers can run out of retries and get 409 or 500.

## Consequences

- `SC-301` is verified by `PurchaseConcurrencyTests`: 200 parallel attempts for the last 50 tickets, 50 repetitions, never
  oversold, every refusal the 400.
- The row lock statements are raw SQL naming `tenant_id` (plan.md Complexity Tracking). Availability is read through
  `IOrderRepository.GetTicketCountsAsync`, the seam for a cached decorator in Phase 2 (`INT-04`).
