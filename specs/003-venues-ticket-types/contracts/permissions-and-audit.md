# Contract delta: permissions and audit records

**Feature**: 003-venues-ticket-types

Extends [002 security-http.md](../../002-tenancy-auth-audit/contracts/security-http.md) and
[002 audit-records-api.md](../../002-tenancy-auth-audit/contracts/audit-records-api.md). The
credential, claims, rate limits, CORS and order of checks are unchanged. Every new operation
returns 401, then 403, then 400 (validation), then 404 (not the caller's organizer), then
409 (stale version), then 400/409 (business rules, including the ended-event rule and
duplicate names), in that order (FR-221).

## Permissions per new operation (FR-220)

| Operation | Permission | `organizer-admin` | `event-manager` | `door-staff` |
|---|---|---|---|---|
| `GET /api/v1/venues` | `venues:read` | 200 | 200 | 200 |
| `GET /api/v1/venues/{id}` | `venues:read` | 200 | 200 | 200 |
| `POST /api/v1/venues` | `venues:write` | 201 | 201 | 403 |
| `PUT /api/v1/venues/{id}` | `venues:write` | 200 | 200 | 403 |
| `DELETE /api/v1/venues/{id}` | `venues:write` | 204 | 204 | 403 |
| `GET /api/v1/events/{eventId}/ticket-types` | `ticket-types:read` | 200 | 200 | 200 |
| `GET /api/v1/events/{eventId}/ticket-types/{id}` | `ticket-types:read` | 200 | 200 | 200 |
| `POST /api/v1/events/{eventId}/ticket-types` | `ticket-types:write` | 201 | 201 | 403 |
| `PUT /api/v1/events/{eventId}/ticket-types/{id}` | `ticket-types:write` | 200 | 200 | 403 |
| `DELETE /api/v1/events/{eventId}/ticket-types/{id}` | `ticket-types:write` | 204 | 204 | 403 |

The 002 rows (events, audit records) are unchanged. Setting an event's venue needs only
`events:write`. In OpenAPI, each operation's description names its permission, through the
existing `AuthorizationOperationFilter`.

## Audit records

New `itemType` values and actions:

| `itemType` | Actions | Written when |
|---|---|---|
| `venue` | `venue.created`, `venue.updated`, `venue.deleted` | each successful venue create, update, delete |
| `ticket-type` | `ticket-type.created`, `ticket-type.updated`, `ticket-type.deleted` | each successful ticket type create, update, delete |

Example `ticket-type.updated` for a price change (US4-3):

```json
{
  "action": "ticket-type.updated",
  "itemType": "ticket-type",
  "itemId": "0193f3c1-4d5e-7f60-8a1b-2c3d4e5f6a70",
  "actor": { "id": "max", "name": "Max Manager" },
  "outcome": "succeeded",
  "changes": [ { "field": "price", "oldValue": "25.00", "newValue": "30.00" } ]
}
```

- `GET /api/v1/audit-records?itemType=venue&itemId=<id>` and `?itemType=ticket-type&itemId=<id>`
  return the item's whole history, including after it is deleted (US4-5).
- A refused or failed change writes no record. Soft-deleting an event writes only `event.deleted`.
- The audit list parameters, order and permission (`audit:read`) are unchanged.
