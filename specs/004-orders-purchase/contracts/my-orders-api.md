# Contract: Attendee orders API v1

**Feature**: 004-orders-purchase

Code-first (`API09`). Base path `/api/v1/me/orders`. Every operation needs the permission
`orders:buy` (role `attendee`) and only ever sees orders whose attendee is the signed-in user
(`sub` claim) in the signed-in organizer (`tenant_id` claim). Another attendee's or organizer's
order is **404**. Order of checks: 429 (global and `purchase` limits; the limiter runs before
authentication challenges, as in 002) → 401 → 403 → 400 (`Idempotency-Key`) → idempotency replay /
422 / 409 → 400 (body) → 404 → business rules. The FR-323 order (401 → 403 → 404) holds among
those checks. Success bodies use the
`{ "data": …, "meta": {} }` envelope; errors are ProblemDetails with `traceId` and `correlationId`.
Idempotency behaviour is defined in [idempotency.md](idempotency.md).

## Resource: `OrderResponse`

```json
{
  "id": "0193f8a0-1c2d-7e3f-8a4b-5c6d7e8f9a01",
  "eventId": "0193f1d2-5eed-7000-8000-000000000001",
  "eventTitle": "Spring Concert",
  "status": "paid",
  "currency": "EUR",
  "total": 75.00,
  "ticketCount": 3,
  "buyerName": "Ada Attendee",
  "buyerEmail": "ada@example.com",
  "placedAt": "2026-12-03T10:00:00.000001Z",
  "holdExpiresAt": "2026-12-03T10:15:00.000001Z",
  "paidAt": "2026-12-03T10:02:10.000001Z",
  "cancelledAt": null,
  "expiredAt": null,
  "refundedAt": null,
  "lines": [
    {
      "ticketTypeId": "0193f3c1-4d5e-7f60-8a1b-2c3d4e5f6a70",
      "ticketTypeName": "General admission",
      "unitPrice": 25.00,
      "quantity": 3,
      "lineTotal": 75.00
    }
  ],
  "payment": {
    "outcome": "succeeded",
    "amount": 75.00,
    "currency": "EUR",
    "declineReason": null,
    "attemptedAt": "2026-12-03T10:02:09.000001Z"
  },
  "declinedPaymentCount": 0,
  "tickets": [
    { "id": "0193f8a0-…", "code": "7ZK3M9Q2XH4T8V1B6N0C5R2W8E", "ticketTypeId": "0193f3c1-…", "status": "valid" }
  ],
  "version": 4,
  "createdAt": "2026-12-03T10:00:00.000001Z",
  "updatedAt": "2026-12-03T10:02:10.000001Z"
}
```

- `status` is the **effective** status: `awaitingPayment`, `paid`, `cancelled`, `expired`,
  `refunded`. An order whose hold has ended is `expired` even before the service stores it.
- `holdExpiresAt` is `null` for a 0-total order.
- `payment` is the latest charge attempt (`null` before any); `outcome` is `pending`, `succeeded`,
  `declined`, `failed` or `unknown`. No card data and no token ever appear.
- `tickets` is empty unless the order is `paid` or `refunded` (then every ticket is `void`).
- `ticketTypeId` on a line can be `null` if the ticket type was later deleted; the name and price
  stay.

`OrderSummaryResponse` (list items) has `id`, `eventId`, `eventTitle`, `status`, `currency`,
`total`, `ticketCount`, `placedAt`, `holdExpiresAt`.

## Place: `POST /api/v1/me/orders`

`Idempotency-Key` required. Rate limit `purchase` (FR-324). Request:

```json
{
  "eventId": "0193f1d2-5eed-7000-8000-000000000001",
  "buyerName": "Ada Attendee",
  "buyerEmail": "ada@example.com",
  "lines": [ { "ticketTypeId": "0193f3c1-4d5e-7f60-8a1b-2c3d4e5f6a70", "quantity": 3 } ]
}
```

| Field | Rules |
|---|---|
| `eventId` | required GUID |
| `buyerName` | required; trimmed; 1–200 |
| `buyerEmail` | required; valid email; ≤ 254 |
| `lines` | required; 1–10 items; distinct `ticketTypeId`; Σ `quantity` ≤ `Orders:MaxTicketsPerOrder` (10) |
| `lines[i].ticketTypeId` | required GUID; a ticket type of `eventId` |
| `lines[i].quantity` | integer ≥ 1 |

| Outcome | Status | Body / `errors` key | Headers |
|---|---|---|---|
| Placed (total > 0) | 201 | `OrderResponse`, `status: awaitingPayment` | `Location: /api/v1/me/orders/{id}` |
| Placed (total = 0) | 201 | `OrderResponse`, `status: paid`, tickets issued (FR-331) | `Location` |
| Field rule broken (each problem listed) | 400 | `lines`, `lines[0].quantity`, `buyerEmail`, … | |
| Event unknown, foreign, deleted or ended | 400 | `eventId`: "The event is not on sale." | |
| Ticket type not of this event | 400 | `lines[0].ticketTypeId`: "This ticket type is not part of the event." | |
| Outside the sales period | 400 | `lines[0].ticketTypeId`: "General admission is not on sale." | |
| Not enough tickets (also when racing) | 400 | `type: …/not-enough-tickets`, `shortages: [{ "ticketTypeId", "ticketTypeName", "requested", "available" }]`, `errors.lines[i].quantity`: "Only 2 tickets of General admission remain." | |

The race loser gets exactly this 400, never 409 (FR-304).

## List: `GET /api/v1/me/orders`

Query: `page` (≥ 1, default 1), `pageSize` (1–100, default 20). Any other parameter → 400. Newest
first, tie-break `id`. `200 { "data": [OrderSummaryResponse], "meta": { page, pageSize, totalCount,
totalPages } }`. A page past the end returns `data: []` with correct `meta`.

## Get: `GET /api/v1/me/orders/{orderId}`

`200 OrderResponse`, or 404. If a payment outcome is `unknown`, the service asks the provider first
(research R59); if the provider can't be reached, it still answers with `payment.outcome: unknown`.

## Pay: `POST /api/v1/me/orders/{orderId}/pay`

`Idempotency-Key` required. Rate limit `purchase`. Request:

```json
{ "paymentToken": "tok_sandbox_success" }
```

| Field | Rules |
|---|---|
| `paymentToken` | required; 1–200 characters; a one-time token the provider issued to the attendee's app. Never stored or logged. |

| Outcome | Status | Body | Stored for replay |
|---|---|---|---|
| Charged | 200 | `OrderResponse`, `status: paid`, tickets | yes |
| Declined | 402 | ProblemDetails `type: …/payment-declined`, `declineReason: "Insufficient funds."`, `declinedPaymentCount`, `holdExpiresAt`; order stays `awaitingPayment` | yes |
| Token invalid, expired or used | 400 | `paymentToken`: "The payment token was rejected by the payment provider." No charge. | yes |
| Order expired, cancelled, paid, refunded, or its event deleted | 400 | `orderId`: "This order can't be paid because it is expired." | yes |
| Charge succeeded after the order expired (grace ended during the call) | 400 | `orderId`: "This order expired before the payment completed; the charge is being refunded." Charge reversed automatically. | yes |
| 5 declined attempts already | 400 | `orderId`: "This order had 5 declined payments; place a new order." | yes |
| Another payment of this order in progress or unknown | 409 | "A payment for this order is in progress." | no |
| Provider unavailable or no answer in time | 503 | `type: …/payment-unavailable`, "The payment could not be completed. Retry with the same Idempotency-Key." | no |
| Not found | 404 | | yes |

A payment that started before the hold ended completes the order even if it finishes after the hold
end (US3-5). A retry after 503 with the same key never charges twice (research R59).

## Cancel: `POST /api/v1/me/orders/{orderId}/cancel`

No body, no `Idempotency-Key`.

| Outcome | Status | Body |
|---|---|---|
| Cancelled | 200 | `OrderResponse`, `status: cancelled`; tickets available at once |
| Not awaiting payment (expired, cancelled, paid, refunded; includes 0-total orders) | 400 | `orderId`: "Only orders awaiting payment can be cancelled." |
| A payment is in progress or its outcome is unknown | 409 | "A payment for this order is in progress." |
| Not found | 404 | |
