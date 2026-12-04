# Contract delta: ticket types and events

**Feature**: 004-orders-purchase

Additive changes to [003 ticket-types-api.md](../../003-venues-ticket-types/contracts/ticket-types-api.md)
and the events API. Paths, permissions and existing fields are unchanged.

## `TicketTypeResponse` gains three fields

```json
{
  "…": "existing fields",
  "ticketsSold": 37,
  "ticketsHeld": 3,
  "ticketsAvailable": 260
}
```

- `ticketsSold`: admissions of `paid` orders.
- `ticketsHeld`: admissions of orders awaiting payment whose hold (or payment grace period) is still
  running.
- `ticketsAvailable` = `quantity − ticketsSold − ticketsHeld`, never below 0 and never above
  `quantity`.
- Computed at read time from orders (research R55), in the list and the single view.

## Ticket type update and delete: new refusals (FR-321)

"Sold or held" = `ticketsSold + ticketsHeld`, computed inside the event lock.

| Operation | Condition | Status | `errors` key |
|---|---|---|---|
| `PUT …/ticket-types/{id}` | `quantity` < sold or held | 400 | `quantity`: "40 tickets of this type have been sold or are held; the quantity can't be lower." |
| `PUT …/ticket-types/{id}` | `currency` changes while sold or held > 0 | 400 | `currency`: "Tickets of this type have been sold; the currency can't change." |
| `DELETE …/ticket-types/{id}` | sold or held > 0 | 400 | `id`: "Tickets of this type have been sold; it can't be deleted." |

Raising the quantity, renaming, editing the description, changing the price or the sales period
stay allowed and never change existing orders (prices are copied at placement).

## Event delete: new refusal (FR-321)

| Condition | Status | Body |
|---|---|---|
| The event has `paid` (not refunded) orders, or an order with a payment in progress or unknown | 409 | ProblemDetails, "The event has sold tickets and can't be deleted." |

Once an event is deleted, its orders awaiting payment can't be paid (400 "cannot be paid").
