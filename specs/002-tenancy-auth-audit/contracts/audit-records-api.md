# Contract: Audit records API v1

**Feature**: 002-tenancy-auth-audit

Read-only list of the caller's organizer's audit records (FR-127). There is no create, update or
delete operation: records are written by the service as a side effect of audited changes
(FR-114–FR-116). Common rules: [security-http.md](security-http.md) and
[001 common-http.md](../../001-foundation-events-crud/contracts/common-http.md).

## Resource: `AuditRecordResponse`

```json
{
  "id": "0193f2a0-1b2c-7d3e-8f40-5a6b7c8d9e0f",
  "occurredAt": "2026-12-01T09:30:12.345678Z",
  "actor": { "id": "ada", "name": "Ada Lovelace" },
  "action": "event.updated",
  "itemType": "event",
  "itemId": "0193f1d2-7c4a-7b3e-9a51-3d2f8e6b1c40",
  "outcome": "succeeded",
  "correlationId": "0193f2a01b2c7d3e8f405a6b7c8d9e0f",
  "changes": [
    { "field": "title", "oldValue": "Spring Jazz Night", "newValue": "Spring Jazz & Blues Night" },
    { "field": "startsAt", "oldValue": "2027-03-01T12:00:00.000000Z", "newValue": "2027-03-01T13:00:00.000000Z" }
  ]
}
```

- `actor.name` is `null` when the credential carried no display name. No email address appears.
- `changes` is `[]` for `event.created` and `event.deleted`, and for an update that changed nothing.
- `outcome` is always `succeeded` in this feature.
- The organizer is never in the response.

Actions in this feature: `event.created`, `event.updated`, `event.deleted`.

## List: `GET /api/v1/audit-records`

Permission: `audit:read` (`organizer-admin` only).

| Query parameter | Type | Default | Meaning |
|---|---|---|---|
| `page` | int ≥ 1 | 1 | Page number. A page beyond the last returns `data: []` with correct `meta`. |
| `pageSize` | int 1–100 | 20 | Page size. |
| `itemType` | string ≤ 50 | — | Exact match, e.g. `event`. |
| `itemId` | GUID | — | Exact match. |
| `actorId` | string ≤ 100 | — | Exact match on `actor.id`. |
| `action` | string ≤ 100 | — | Exact match, e.g. `event.deleted`. |
| `occurredFrom` | timestamp with offset | — | `occurredAt >= occurredFrom`. |
| `occurredTo` | timestamp with offset | — | `occurredAt < occurredTo`. Must be after `occurredFrom` when both are set. |

Any other parameter (including `sort`) → 400 naming it. Order is fixed: `occurredAt` descending,
then `id` descending.

**200**:

```json
{
  "data": [ { "...": "AuditRecordResponse" } ],
  "meta": { "page": 1, "pageSize": 20, "totalCount": 3, "totalPages": 1 }
}
```

| Status | When |
|---|---|
| 400 | Invalid or unknown query parameter |
| 401 | No or invalid credential |
| 403 | Missing `audit:read`, or organizer unknown / suspended |
| 429 | Rate limit |

Listing writes no audit record. Records of deleted events stay listable.

## Other methods

`POST`, `PUT`, `PATCH`, `DELETE` on `/api/v1/audit-records` and `/api/v1/audit-records/{id}` →
405 with `Allow: GET` (collection) or 404 (no item route exists).
