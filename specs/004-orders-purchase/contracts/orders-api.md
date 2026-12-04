# Contract: Organizer orders API v1

**Feature**: 004-orders-purchase

Code-first (`API09`). Base path `/api/v1/orders`. Orders of the caller's organizer only (tenant
from the token); another organizer's order is **404**. Common rules as in
[my-orders-api.md](my-orders-api.md).

## Resource: `AdminOrderResponse`

`OrderResponse` (see [my-orders-api.md](my-orders-api.md)) plus:

```json
{
  "attendeeId": "auth0|attendee-42",
  "payments": [
    { "id": "…", "kind": "charge", "outcome": "declined", "amount": 75.00, "currency": "EUR",
      "providerReference": "ch_sbx_…", "declineReason": "Insufficient funds.",
      "attemptedAt": "…", "completedAt": "…" },
    { "id": "…", "kind": "charge", "outcome": "succeeded", "amount": 75.00, "currency": "EUR",
      "providerReference": "ch_sbx_…", "declineReason": null, "attemptedAt": "…", "completedAt": "…" }
  ],
  "createdBy": "auth0|attendee-42",
  "updatedBy": "auth0|attendee-42"
}
```

`payments` lists every charge and refund attempt, oldest first. Buyer name and email are shown to
organizer users of the same organizer only (FR-328).

`AdminOrderSummaryResponse` (list items) = `OrderSummaryResponse` + `buyerName`, `buyerEmail`.

## List: `GET /api/v1/orders`

Permission `orders:read`.

| Parameter | Rules |
|---|---|
| `page`, `pageSize` | as everywhere: ≥ 1; 1–100, default 20 |
| `eventId` | GUID |
| `ticketTypeId` | GUID; orders with a line of this type |
| `status` | `awaitingPayment`, `paid`, `cancelled`, `expired`, `refunded` (effective status) |
| `buyerEmail` | exact match, case-insensitive |
| `placedFrom`, `placedTo` | `Z` or offset required; `placedFrom` ≤ placed time < `placedTo`; `placedFrom` < `placedTo` |
| `sortBy` | `placedAt` (default) or `total` |
| `sortDirection` | `asc` or `desc` (default `desc`); tie-break `id` in the same direction |

Any other parameter or value → 400 with the field name. `200 { "data": [AdminOrderSummaryResponse],
"meta": { page, pageSize, totalCount, totalPages } }`.

## Get: `GET /api/v1/orders/{orderId}`

Permission `orders:read`. `200 AdminOrderResponse` or 404. An `unknown` payment is resolved with the
provider first, as for the attendee view.

## Refund: `POST /api/v1/orders/{orderId}/refund`

Permission `orders:refund` (`organizer-admin`). `Idempotency-Key` required. No body (an empty
body or `{}`). Always a full refund.

| Outcome | Status | Body | Stored for replay |
|---|---|---|---|
| Refunded | 200 | `AdminOrderResponse`, `status: refunded`, every ticket `void`; tickets available again; one `order.refunded` audit record | yes |
| Already refunded | 400 | `orderId`: "This order is already refunded." | yes |
| Not paid (awaiting payment, cancelled, expired) | 400 | `orderId`: "Only paid orders can be refunded." | yes |
| Another refund of this order in progress | 409 | "A refund for this order is in progress." | no |
| Provider declined the refund | 502 | `type: …/refund-declined`, `declineReason`; order and tickets unchanged; a retry with the same key starts a new refund attempt | no |
| Provider unavailable or no answer | 503 | `type: …/payment-unavailable`; order unchanged until resolved | no |
| Not found (includes another organizer's order) | 404 | | yes |

A 0-total order is refunded without calling the provider (FR-331). Two administrators refunding at
the same moment: one 200, the other 409 (or 400 "already refunded" if it arrives after), and the
provider records exactly one refund (US5-7).
