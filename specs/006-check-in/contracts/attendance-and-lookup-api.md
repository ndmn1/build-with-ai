# Contract: attendance summary and ticket lookup

**Feature**: 006-check-in | Rules: spec FR-512, FR-513, FR-515, FR-523 | Decisions: research R87, R89

Same conventions as [check-ins-api.md](check-ins-api.md): bearer token, envelope, ProblemDetails, and the order
401 → 403 → 404.

## GET /api/v1/events/{eventId}/attendance: attendance summary

Permission `check-ins:read`. Safe, no key, no query parameters (any → 400).

200 `data`:

```json
{
  "eventId": "0193…",
  "issued": 120,
  "checkedIn": 45,
  "notYet": 75,
  "ticketTypes": [
    { "ticketTypeId": "0193…", "ticketTypeName": "General admission", "issued": 100, "checkedIn": 40, "notYet": 60 },
    { "ticketTypeId": "0193…", "ticketTypeName": "VIP", "issued": 20, "checkedIn": 5, "notYet": 15 }
  ]
}
```

- `issued` counts valid tickets and tickets that were checked in (also those refunded afterwards); void tickets that
  were never checked in are not counted.
- `checkedIn` equals the number of check-ins of the event. `notYet` is the number of valid tickets without a
  check-in. `issued = checkedIn + notYet`, in total and per ticket type, and the three numbers come from one
  statement, so they agree with each other in every response.
- Every ticket type of the event is listed, with zeros if it has no tickets. A group whose type was deleted keeps its
  name and has `ticketTypeId: null`. An event with no check-ins shows `checkedIn: 0`.
- `meta` is `{}`. Another organizer's or an unknown event → 404.

## POST /api/v1/events/{eventId}/ticket-lookups: look a ticket up

Permission: `check-ins:write` **or** `check-ins:read` (policy `check-ins:lookup`: organizer-admin, event-manager,
door-staff). It changes nothing and needs no `Idempotency-Key`. It is a POST so that the ticket code, a secret,
is in the body and never in a URL (research R87).

Body: `{ "ticketCode": "01HZX3K9M2Q7V8W4R6T5Y0B1CD" }`. Blank or missing → 400. The code is normalized as in
research R86.

200 `data`:

```json
{
  "status": "checkedIn",
  "eventId": "0193…",
  "eventTitle": "Spring Festival",
  "ticketTypeName": "General admission",
  "checkIn": { "checkedInAt": "2026-12-05T18:02:11Z", "gate": "North door", "staffName": "Dana Door" }
}
```

| `status` | Meaning | `checkIn` |
|---|---|---|
| `valid` | a valid ticket without a check-in | absent |
| `void` | a void ticket that was never checked in | absent |
| `checkedIn` | has a check-in (also if later voided) | present |

`eventId` and `eventTitle` are those of the ticket's event, which may differ from the route's event, so staff see
the mismatch without a refusal; the response never contains the buyer, the order or the full code.

| Status | When |
|---|---|
| 404 `ticket-code-not-recognized` | malformed, unknown or another organizer's code (identical) |
| 404 `not-found` | event unknown or another organizer's |
| 400 / 401 / 403 | blank code / no credential / attendee |
| 429 | the global limit, with `Retry-After` |
