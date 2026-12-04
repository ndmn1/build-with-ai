# Contract: check-ins

**Feature**: 006-check-in | Rules: spec FR-501–FR-511, FR-514, FR-515 | Decisions: research R84, R85, R87, R88

All routes are under `/api/v1/events/{eventId}`, need a bearer token, and answer in the standard envelope
(`{ "data": …, "meta": … }`) or ProblemDetails with `traceId` and `correlationId`. Order of checks for every
operation: 401 (no valid credential) → 403 (missing permission) → 404 (event or data of another organizer).
The organizer and the staff member come only from the token.

## POST /api/v1/events/{eventId}/check-ins: check a ticket in

Permission `check-ins:write` (organizer-admin, door-staff). Needs an `Idempotency-Key` header and counts
against the `check-in` rate limit.

Headers: `Idempotency-Key: <1–100 printable characters>` (required), `Content-Type: application/json`.

Body:

```json
{ "ticketCode": "01HZX3K9M2Q7V8W4R6T5Y0B1CD", "gate": "North door" }
```

| Field | Rules |
|---|---|
| `ticketCode` | Required (blank or missing → 400). Normalized as in research R86; anything that is not a code after that is refused as not recognized, not as a 400. |
| `gate` | Optional. Trimmed; empty after trimming means no gate; more than 100 characters → 400 |

Unknown body fields (including `tenantId`, `organizerId`, `staffId`) are ignored.

### 201 Created: admitted

`Location` points at the event's check-in list. Body `data`:

```json
{
  "id": "0193…",
  "eventId": "0193…",
  "eventTitle": "Spring Festival",
  "ticketId": "0193…",
  "ticketTypeName": "General admission",
  "checkedInAt": "2026-12-05T18:02:11Z",
  "gate": "North door",
  "staffName": "Dana Door"
}
```

No buyer name or email, no order and no full code. `meta` is `{}`. A repeat of the same request (same key, same
body, same staff member) within the retention period returns this same status, body and time, with the header
`Idempotency-Replayed: true`, and records nothing.

### Refusals (no check-in recorded, no audit record)

| Status | `type` (after `…/problems/`) | When | Extension members |
|---|---|---|---|
| 404 | `ticket-code-not-recognized` | malformed code, unknown code, or another organizer's code (identical) | none |
| 404 | `not-found` | `eventId` unknown or another organizer's | none |
| 422 | `check-in-not-open` | event deleted, or now is outside `startsAt − 4 h` … `endsAt + 4 h` (configurable) | `opensAt`, `closesAt`; `eventDeleted: true` instead when deleted |
| 422 | `ticket-for-different-event` | the ticket is for another event of the organizer | `ticketEventId`, `ticketEventTitle` |
| 422 | `ticket-already-checked-in` | the ticket has a check-in | `checkedInAt`, `gate`, `staffName` of the first check-in |
| 422 | `ticket-void` | the ticket was voided by a refund and was not checked in | none |

When several reasons apply, the first of this order wins: code not recognized; event not found / not open;
different event; already checked in; void. A refusal is never a 409: the key is stored with it, so a repeat
with the same key returns the same refusal even if things have changed since (US2-7).

### Other outcomes

| Status | When |
|---|---|
| 400 | missing or invalid `Idempotency-Key` (field `Idempotency-Key`), blank `ticketCode`, over-long `gate`, malformed JSON |
| 401 / 403 | no credential / a role without `check-ins:write` (event manager, attendee) |
| 409 | `idempotency-key-in-use`: the same key is still being processed. The key is released, so a retry runs again |
| 422 | `idempotency-key-reused`: the same key with a different body or path |
| 429 | the `check-in` limit or the global limit, with `Retry-After`; nothing is recorded and the key is not used |
| 413 / 415 | body too large / not `application/json`, as for every endpoint |

Keys belong to the signed-in staff member in their organizer, so two staff members can use the same key
(US2-8). Two scanners checking in the same ticket at the same moment with different keys: exactly one gets 201,
the other 422 `ticket-already-checked-in` (FR-511).

## GET /api/v1/events/{eventId}/check-ins: list check-ins

Permission `check-ins:read` (organizer-admin, event-manager, door-staff). Safe, no key.

Query parameters (anything else → 400, which also refuses unknown filter or sort fields; the order is fixed):

| Parameter | Rules |
|---|---|
| `cursor` | Opaque value from a previous `meta.nextCursor`; a malformed one → 400 on `cursor` |
| `pageSize` | 1–100, default 20 |
| `gate` | Exact match, case-insensitive |
| `staffId` | Exact match on the identifier recorded with the check-in |
| `from`, `to` | UTC timestamps, both inclusive on `checkedInAt`; `from` after `to` → 400 |

Order: `checkedInAt` descending, then `id` descending. Rows are positioned by `(checkedInAt, id)`, so a check-in
that arrives while someone pages is neither skipped nor repeated.

200 `data` is a list of:

```json
{ "id": "0193…", "ticketId": "0193…", "codePrefix": "01HZ", "ticketTypeName": "General admission",
  "checkedInAt": "2026-12-05T18:02:11Z", "gate": "North door", "staffId": "dana", "staffName": "Dana Door" }
```

`meta` is `{ "pageSize": 20, "nextCursor": "…", "hasMore": true }`; `nextCursor` is absent when `hasMore` is
false. An event with no check-ins gives `data: []` and `{ "pageSize": 20, "hasMore": false }`. `ticketTypeName` is
the name at check-in time. Another organizer's event → 404.
