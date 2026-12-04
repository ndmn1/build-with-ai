# Contract delta: roles, permissions, rate limits and audit records

**Feature**: 004-orders-purchase

Extends [003 permissions-and-audit.md](../../003-venues-ticket-types/contracts/permissions-and-audit.md).
The credential and claims are unchanged; `attendee` is a new value of the `role` claim.

## Permissions per new operation (FR-322)

| Operation | Permission | `organizer-admin` | `event-manager` | `door-staff` | `attendee` |
|---|---|---|---|---|---|
| `POST /api/v1/me/orders` | `orders:buy` | 403 | 403 | 403 | 201 |
| `GET /api/v1/me/orders` | `orders:buy` | 403 | 403 | 403 | 200 |
| `GET /api/v1/me/orders/{orderId}` | `orders:buy` | 403 | 403 | 403 | 200 (own) / 404 |
| `POST /api/v1/me/orders/{orderId}/pay` | `orders:buy` | 403 | 403 | 403 | 200 (own) / 404 |
| `POST /api/v1/me/orders/{orderId}/cancel` | `orders:buy` | 403 | 403 | 403 | 200 (own) / 404 |
| `GET /api/v1/orders` | `orders:read` | 200 | 200 | 403 | 403 |
| `GET /api/v1/orders/{orderId}` | `orders:read` | 200 | 200 | 403 | 403 |
| `POST /api/v1/orders/{orderId}/refund` | `orders:refund` | 200 | 403 | 403 | 403 |

The `attendee` role gets **no** 001–003 permission: every events, venues, ticket types and audit
records operation returns 403 for it. Every new operation returns 401 without a valid credential,
403 without its permission (or for a deactivated organizer), and 404 for another organizer's or
another attendee's order (FR-323, `TST-04`).

## Rate limits (FR-324)

| Policy | Applies to | Partition | Default |
|---|---|---|---|
| global (002) | every request | `user:<sub>` / `ip:<address>` | unchanged |
| `purchase` | place, pay | `user:<sub>`; no `purchase` limit without an authenticated user (the global per-address limit applies) | 10 per 60 s (`RateLimiting:Purchase`) |

429 with `Retry-After` and ProblemDetails, as in 002. A rate-limited request does not use its
`Idempotency-Key`. The limiter runs before authorization, so a caller without `orders:buy` (for
example door staff) also counts against `purchase` and may get 429 before 403.

## Audit records (FR-325, `SEC-07`)

Item type `order`. One record per action, in the same transaction as the change, append-only.
Readable through the 002 `GET /api/v1/audit-records?itemType=order` (`audit:read`).

| Action | When | Actor | `changes` |
|---|---|---|---|
| `order.placed` | order placed | attendee | `status` (null → `awaitingPayment` or `paid`), `total`, `currency`, `ticketCount`, `eventId` |
| `order.paid` | charge succeeded, or 0-total order placed | attendee (or the actor whose request resolved an unknown payment) | `status`, `amount`, `currency`, `providerReference` |
| `order.cancelled` | attendee cancelled | attendee | `status`, `amount`, `currency` |
| `order.expired` | expiry first stored | `system` | `status`, `amount`, `currency` |
| `order.refunded` | refund succeeded | organizer user | `status`, `amount`, `currency`, `providerReference` |
| `order.charge-reversed` | the automatic refund of a charge confirmed after the order expired succeeded | `system` | `amount`, `currency`, `providerReference` |

Each record has the actor ID and name, time, outcome and correlation ID (002). No record contains
the buyer's name or email, the payment token or any card data. Declined, rejected and unknown
payment attempts write no audit record (they change no order state an auditor needs; they are kept
as payment rows).
