# Contract: Ticket types API v1

**Feature**: 003-venues-ticket-types

Code-first (`API09`), with the same common rules as [venues-api.md](venues-api.md). Ticket types
are always reached through their event (FR-213).

Base path: `/api/v1/events/{eventId}/ticket-types`. For every operation, the event must exist, be
the caller's organizer's, and not be deleted. Otherwise the result is **404**. This also applies to
a ticket type addressed through another event of the same organizer (US3-10, US3-11).

## Resource: `TicketTypeResponse`

```json
{
  "id": "0193f3c1-4d5e-7f60-8a1b-2c3d4e5f6a70",
  "eventId": "0193f1d2-5eed-7000-8000-000000000001",
  "name": "General admission",
  "description": "Standing area.",
  "price": 25.00,
  "currency": "EUR",
  "quantity": 300,
  "salesStartsAt": null,
  "salesEndsAt": "2027-03-01T12:00:00Z",
  "version": 1,
  "createdAt": "2026-12-02T09:05:00.000001Z",
  "createdBy": "max",
  "updatedAt": "2026-12-02T09:05:00.000001Z",
  "updatedBy": "max"
}
```

`price` is a JSON number whose number of decimal places matches the currency's minor units
(`25.00` EUR, `1500` JPY, `1.500` KWD).

## Create: `POST /api/v1/events/{eventId}/ticket-types`

Permission `ticket-types:write`. Request:

```json
{
  "name": "General admission",
  "description": "Standing area.",
  "price": 25,
  "currency": "eur",
  "quantity": 300,
  "salesEndsAt": "2027-03-01T13:00:00+01:00"
}
```

| Field | Rules |
|---|---|
| `name` | required; trimmed; 1–100; unique in the event ignoring case |
| `description` | optional; ≤ 1 000 |
| `price` | required; number 0–1 000 000; no more decimals than the currency allows (`10.005` EUR and `10.5` JPY → 400) |
| `currency` | required; ISO 4217 code, any case; returned upper-case; same as the event's other ticket types |
| `quantity` | required; integer 1–1 000 000 |
| `salesStartsAt` | optional; `Z` or offset required; before the event's end |
| `salesEndsAt` | optional; `Z` or offset required; after `salesStartsAt`; not after the event's end |

| Outcome | Status | Body / `errors` key | Headers |
|---|---|---|---|
| Created | 201 | `{ "data": TicketTypeResponse, "meta": {} }` | `Location: /api/v1/events/{eventId}/ticket-types/{id}` |
| Field rule broken | 400 | per field | |
| Event has ended | 400 | `eventId`: "The event has ended; its ticket types can't be changed." | |
| Event already has 50 ticket types | 400 | `eventId`: "An event can have at most 50 ticket types." | |
| Different currency from the event's other ticket types | 400 | `currency`: "All ticket types of this event use EUR." | |
| Sales end after the event's end | 400 | `salesEndsAt`: "Sales end can't be after the event ends." | |
| Only a sales start, at or after the event's end | 400 | `salesStartsAt`: "Sales start must be before the event ends." | |
| Venue capacity would be exceeded (also when requests race) | 400 | `quantity`: "The venue holds 500 tickets and this event already offers 400; this change would offer 550." | |
| Event unknown, deleted, other organizer's | 404 | ProblemDetails | |
| Name already used in this event | 409 | `detail`: "This event already has a ticket type with this name." | |

Creating a ticket type does not change the event's `version`, `updatedAt` or `updatedBy`.

## Get: `GET /api/v1/events/{eventId}/ticket-types/{id}`

Permission `ticket-types:read`. 200 `{ "data": TicketTypeResponse, "meta": {} }`, or 404 when the
event or the ticket type isn't reachable as described above. This also works after the event has
ended.

## List: `GET /api/v1/events/{eventId}/ticket-types`

Permission `ticket-types:read`.

| Query parameter | Type | Default | Rules |
|---|---|---|---|
| `page` | int | 1 | ≥ 1 |
| `pageSize` | int | 20 | 1–100 |
| `sort` | string | `price` | `price`, `name`, `salesStartsAt` or `createdAt`, optional `-` prefix |

Any other parameter → 400. Every order is tie-broken by `id` ascending. Ticket types with no
`salesStartsAt` come last in ascending order and first in descending order.

```json
{
  "data": [ TicketTypeResponse, ... ],
  "meta": { "page": 1, "pageSize": 20, "totalCount": 2, "totalPages": 1, "ticketsOffered": 450 }
}
```

`meta.ticketsOffered` is the sum of `quantity` over **all** the event's ticket types, whatever the
page.

## Update: `PUT /api/v1/events/{eventId}/ticket-types/{id}`

Permission `ticket-types:write`. Replaces every field. Request: the create body plus
`"version": <last read>`. Field and event rules are the same as for create. The capacity check
compares the other ticket types plus the new quantity, and the 50 limit does not apply.

| Outcome | Status | Body |
|---|---|---|
| Updated | 200 | `{ "data": TicketTypeResponse (new version), "meta": {} }` |
| Rule broken | 400 | as for create |
| Event or ticket type not reachable | 404 | ProblemDetails |
| Stale `version` | 409 | `detail`: "The ticket type was changed by someone else. Fetch it again and retry." |
| Name already used by another ticket type of this event | 409 | as for create |

## Delete: `DELETE /api/v1/events/{eventId}/ticket-types/{id}`

Permission `ticket-types:write`. No body, no version. Permanent. The event's `ticketsOffered` drops
by the deleted quantity. Deleting the event's last ticket type frees the currency.

| Outcome | Status | Body |
|---|---|---|
| Deleted | 204 | none |
| Event has ended | 400 | `errors.eventId` as above |
| Event or ticket type not reachable (including already deleted) | 404 | ProblemDetails |

## Other methods

Any other method on the collection or item route → 405 with `Allow`.
