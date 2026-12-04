# 0023. Cursor paging, refusals as 404 and 422, and lookups as POST

- Status: Accepted
- Date: 2026-12-05
- Feature: 006-check-in
- Related: R84, R87, R88; FR-502, FR-508, FR-512, FR-514; API-09, API-10

## Context

The check-in list grows while staff page through it, the door app must act on a refusal reason without parsing text, and the
`Idempotency-Key` middleware stores answers so a retried request gets the same answer.

## Decision

- **Cursor paging** for the check-in list (the first in the API): `CursorPage<T>` with `PageSize`, `NextCursor` and `HasMore`, an
  opaque base64url cursor of `(checked_in_at, id)`, keyset order `(checked_in_at, id) DESC` over the index
  `ix_check_ins_tenant_id_event_id_checked_in_at_id`, and `pageSize + 1` rows to know whether there is more. A check-in that
  arrives between two pages is neither skipped nor repeated, which offset paging cannot promise. The envelope carries
  `pageSize`, `nextCursor` (absent on the last page) and `hasMore`. There is no `sort`: the order is fixed, and any unknown query
  parameter is a 400.
- **Refusals are 404 and 422, never 409.** "Code not recognized" is 404 `ticket-code-not-recognized` and is identical for a
  malformed, unknown and another organizer's code. "Check-in not open", "ticket for different event", "ticket already checked in"
  and "ticket void" are 422 with their own `type` and extension members. The middleware stores 2xx and 4xx answers other than 409,
  so every refusal replays as the same refusal; 409 stays for "key in use" and conflicts.
- **The ticket lookup is a POST** (`/ticket-lookups`) with the code in the body. A code is a secret and must not be in a URL, an
  access log or a browser history. It changes nothing and needs no key.
- **The lookup policy is any-of** (`check-ins:write` or `check-ins:read`), written as a requirement and handler and not part of
  `Permissions.All`, so it is not a grantable permission of its own.

## Alternatives considered

- **Offset paging.** Rejected: it shifts while new check-ins arrive.
- **409 for "already checked in".** Rejected: the key middleware does not store 409, so a retry would be judged again.
- **`GET /tickets/{code}`.** Rejected: the code would be logged in URLs.
- **One 422 with a reason field.** Rejected: clients branch on `type`, the same way as the other errors of the API.

## Consequences

- Other lists can adopt `CursorPage<T>` without new infrastructure.
- A door app maps five `type` values to five screens, and a retry after a lost answer shows the same screen.
