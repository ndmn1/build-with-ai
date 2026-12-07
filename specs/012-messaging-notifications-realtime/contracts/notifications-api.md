# Contract: Notification endpoints

Covers FR-1218, FR-1220 and Story 4. All paths are under `/api/v1`, kebab-case, JSON, authenticated (`SEC-01`). Every success
uses the `data + meta` envelope and every error is ProblemDetails with `traceId` and `correlationId` (`API-05`, `API-06`).
Another organizer's resource is 404 (`SEC-06`). Permissions are checked by policy (`SEC-02`); new constants in `Permissions`:

| Permission | Held by |
|---|---|
| `notifications:read` | `organizer-admin` |
| `notifications:manage` | `organizer-admin` |

Request bodies are validated with FluentValidation before reaching the service; a failure is 400 with field `errors`.
Unknown query parameters are 400 (`AllowedQueryParameters`). Concurrency is the body `version` as in ADR 0004: a stale one is
409.

## Notification settings

### `GET /notification-settings` — `notifications:read`

200 with the organizer's settings, or the defaults when none are stored (`version: 0`, `enabled: false`).

```json
{ "data": { "enabled": true, "language": "en", "senderName": "Acme Events",
            "replyTo": "support@organizer.example", "smsSenderId": "ACME",
            "attendeeConfirmations": { "email": true, "sms": false }, "version": 3 },
  "meta": { } }
```

### `PUT /notification-settings` — `notifications:manage`

Replaces the settings. Body has the same fields plus `version` (0 or absent when none stored yet). 200 with the stored settings.
Validation: `language` among the shipped languages; `senderName` ≤ 100 characters without control characters; `replyTo` a valid
email ≤ 254; `smsSenderId` 3 to 11 letters or digits starting with a letter; `attendeeConfirmations.sms` true is accepted even
though attendees have no phone yet (it takes effect when one is stored). 409 on a stale `version`. One audit record
`notification-settings.updated` in the same save, naming the user and changed fields, with contact values masked.

## Alert preferences

### `GET /alert-preferences` — `notifications:read`

Offset page (default 20, max 100; `page`, `pageSize`), sorted by `userId`. Items: `{ userId, email (masked), phone (masked),
subscriptions: [{ kind, channel, changeKinds }], version }`.

### `GET /alert-preferences/{userId}` — `notifications:read`

200 with the same item, addresses **masked** (a client that needs to show the stored address asks for none; the full value is
never returned). 404 when none exist for that user in this organizer.

### `PUT /alert-preferences/{userId}` — `notifications:manage`

Creates or replaces the user's preference (idempotent). 201 with `Location` when created, 200 when replaced.

```json
{ "email": "jo@organizer.example", "phone": "+84901234567", "version": 0,
  "subscriptions": [
    { "kind": "order-paid", "channel": "email" },
    { "kind": "order-refunded", "channel": "sms" },
    { "kind": "event-changed", "channel": "email", "changeKinds": ["price", "capacity"] },
    { "kind": "sold-out", "channel": "email" } ] }
```

Validation: `kind` in `order-paid`, `order-cancelled`, `order-refunded`, `order-expired`, `event-changed`, `sold-out`; `channel`
among the registered senders; each channel used by a subscription needs its address (`email`, `phone`); `email` valid; `phone`
E.164 (`+` and 8 to 15 digits); `changeKinds` only with `event-changed`, from `title`, `dates`, `status`, `venue`, `price`,
`capacity`; at most 24 subscriptions; no duplicate `(kind, channel)`; `userId` at most 100 characters without control
characters. A replace that omits `email` or `phone` clears it (full replacement, so a masked value from a GET is not echoed
back). 409 on a stale `version`. Audit `alert-preference.updated` (masked).

### `DELETE /alert-preferences/{userId}` — `notifications:manage`

204. 404 when none. Audit `alert-preference.deleted`.

## Notification messages

A message is one delivery to one recipient on one channel for one event. Shape:

```json
{ "id": "…", "kind": "alert-order-paid", "channel": "email", "recipient": "j***@o***.example",
  "status": "retrying", "attempts": 2, "reason": "timeout", "createdAt": "…", "sentAt": null,
  "eventMessageId": "…" }
```

`recipient` is always masked. `reason` is from the fixed reason list, with no provider text beyond the masked 200 characters.

### `GET /notification-messages` — `notifications:read`

Offset page. Filters: `status` (`queued`, `retrying`, `sent`, `failed`, `skipped`), `channel`, `kind`, `createdFrom`,
`createdTo` (strict UTC, ADR 0007). Sort: `createdAt` (default descending), `status`; ID tie-break. Unknown filter or sort
field is 400 (`API-09`).

### `GET /notification-messages/{id}` — `notifications:read`

200, or 404.

### `POST /notification-messages` — `notifications:manage`

Queues a **test** message: body `{ "channel": "email", "to": "ops@organizer.example" }`. The address is validated for the
channel. 202 Accepted with `Location: /api/v1/notification-messages/{id}` and the message (`status: queued`, `kind: test`). The
dispatcher sends it; the administrator reads the result with the `GET`. Rate limited by policy `notification-test` (default 5
per minute per user; 429 with `Retry-After`). Counts toward the daily cap. Works only while notifications are on for the
organizer: otherwise 422 problem `notifications-off`.

### `POST /notification-messages/{id}/retries` — `notifications:manage`

Asks for a `failed` message to be tried again: status `queued`, attempts 0, due now, expiry extended. 202 with the message.
409 problem `notification-not-retryable` when the status is not `failed` (a `sent` message cannot be sent again this way,
Story 4 #6). 404 for another organizer's message. Safe to repeat: the second call finds `queued` and returns 409.

## Error vocabulary added

| Problem type (slug) | Status | When |
|---|---|---|
| `notification-not-retryable` | 409 | retry of a message that is not `failed` |
| `notifications-off` | 422 | a test message while notifications are off for the organizer |
| `live-updates-unavailable` | 503 | a subscribe attempt while `Live:Enabled` is false (see [live-hub.md](live-hub.md)) |

Everything else uses the existing 400, 401, 403, 404, 409 and 429 types.

## Authorization matrix (tests, `TST-04`)

For each of the 10 operations above: no token → 401; a role without the permission (`event-manager`, `door-staff`,
`attendee`) → 403; a resource of another organizer → 404; suspended organizer → the usual 403 problem.
