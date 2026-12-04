# Contract delta: roles, permissions, rate limit and audit record

**Feature**: 006-check-in

Extends [004 permissions-and-audit.md](../../004-orders-purchase/contracts/permissions-and-audit.md). The
credential and claims are unchanged. `door-staff` is an existing role value.

## Role table (FR-516)

Defined once in `RolePermissions`:

| Role | `check-ins:write` (check in) | `check-ins:read` (view check-ins) |
|---|---|---|
| `organizer-admin` | Yes | Yes |
| `event-manager` | No | Yes |
| `door-staff` | Yes | Yes |
| `attendee` | No | No |

Door staff keep `events:read`, `venues:read` and `ticket-types:read`, and gain no order, refund or write
permission.

## Permission per new operation

| Operation | Permission | `organizer-admin` | `event-manager` | `door-staff` | `attendee` |
|---|---|---|---|---|---|
| `POST /api/v1/events/{eventId}/check-ins` | `check-ins:write` | 201 / refusal | 403 | 201 / refusal | 403 |
| `GET /api/v1/events/{eventId}/check-ins` | `check-ins:read` | 200 | 200 | 200 | 403 |
| `GET /api/v1/events/{eventId}/attendance` | `check-ins:read` | 200 | 200 | 200 | 403 |
| `POST /api/v1/events/{eventId}/ticket-lookups` | `check-ins:lookup` (either) | 200 | 200 | 200 | 403 |

Every new operation returns 401 without a valid credential, 403 without its permission (or for a deactivated
organizer), and 404 for another organizer's event, with the same answer as an unknown one (FR-517, `TST-04`).
Existing operations are unchanged for every role: no existing role gains or loses an old permission. A role
revoked between two scans gets 403 on the next one; earlier check-ins remain.

`check-ins:lookup` is a policy name built from an assertion over the two permission claims. It is not in
`Permissions.All` or in the role table, so the table above is the whole of FR-516.

## Rate limit (FR-518)

| Policy | Applies to | Partition | Default |
|---|---|---|---|
| global (002) | every request | `user:<sub>` / `ip:<address>` | unchanged |
| `check-in` | the check-in action only | `user:<sub>` | 120 per 60 s (`RateLimiting:CheckIn`) |

429 with `Retry-After` and ProblemDetails. A limited request records nothing and does not use its
`Idempotency-Key`. As with `purchase`, the limiter runs before authorization, so a caller without
`check-ins:write` can get 429 before 403. Lookups and reads use only the global limit.

## Audit record (FR-519, `SEC-07`)

Item type `check-in`, action `check-in.admitted`, one record per successful check-in, in the same save as the
check-in, append-only. The item ID is the check-in's id; the actor is the staff member (id and display name from
the token); the changes are:

| Field | Value |
|---|---|
| `ticketId` | the ticket's id |
| `eventId` | the event's id |
| `gate` | the trimmed gate (omitted when none) |

Never in the record: the ticket code, the buyer's name or email. Refused scans (including duplicates) write no
audit record; they are logged with the reason, the event id, the correlation id and the first 4 characters of the
code. The records are readable through `GET /api/v1/audit-records?itemType=check-in` (`audit:read`, unchanged).
