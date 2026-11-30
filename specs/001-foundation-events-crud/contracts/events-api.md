# Contract: Events API v1

**Feature**: 001-foundation-events-crud

The API is code-first (`API09`). The OpenAPI document generated at `/swagger/v1/swagger.json` is
the published contract, and this file is the design it must match. The envelope, error format and
common headers are defined in [common-http.md](common-http.md).

Base path: `/api/v1/events`. JSON property names are camelCase. Timestamps are ISO 8601 and are
always returned in UTC with `Z`.

## Resource: `EventResponse`

```json
{
  "id": "0193f1d2-7c4a-7b3e-9a51-3d2f8e6b1c40",
  "title": "Spring Jazz Night",
  "description": "An evening of live jazz.",
  "startsAt": "2027-03-01T12:00:00Z",
  "endsAt": "2027-03-01T15:00:00Z",
  "version": 1,
  "createdAt": "2026-11-29T08:15:00.123456Z",
  "createdBy": "system",
  "updatedAt": "2026-11-29T08:15:00.123456Z",
  "updatedBy": "system"
}
```

The response never contains the owning organizer (tenant) or the deletion fields.

## Operations

### Create: `POST /api/v1/events`

Request (`Content-Type: application/json`):

```json
{
  "title": "Spring Jazz Night",
  "description": "An evening of live jazz.",
  "startsAt": "2027-03-01T19:00:00+07:00",
  "endsAt": "2027-03-01T22:00:00+07:00"
}
```

| Field | Rules |
|---|---|
| `title` | required; trimmed; 1–200 characters |
| `description` | optional; ≤ 4 000 characters |
| `startsAt` | required; must include `Z` or an explicit offset; not in the past |
| `endsAt` | required; must include `Z` or an explicit offset; strictly after `startsAt` |

Any other property (for example `id`, `version`, `createdBy`, `tenantId`) is ignored.

| Outcome | Status | Body | Headers |
|---|---|---|---|
| Created | 201 | `{ "data": EventResponse, "meta": {} }` | `Location: /api/v1/events/{id}` |
| Invalid field(s), malformed or empty JSON, time without offset | 400 | ProblemDetails with `errors` | |
| Body over the limit (default 1 MB) | 413 | ProblemDetails | |
| Not JSON | 415 | ProblemDetails | |

### Get by ID: `GET /api/v1/events/{id}`

| Outcome | Status | Body |
|---|---|---|
| Found | 200 | `{ "data": EventResponse, "meta": {} }` |
| Unknown, deleted, other organizer's, or malformed `{id}` | 404 | ProblemDetails |

### List: `GET /api/v1/events`

| Query parameter | Type | Default | Rules |
|---|---|---|---|
| `page` | int | 1 | ≥ 1 |
| `pageSize` | int | 20 | 1–100 |
| `title` | string | — | case-insensitive "contains"; trimmed; ≤ 200 |
| `startsFrom` | timestamp with offset | — | inclusive lower bound on `startsAt` |
| `startsTo` | timestamp with offset | — | inclusive upper bound on `startsAt`; `startsFrom ≤ startsTo` |
| `sort` | string | `startsAt` | one of `title`, `startsAt`, `createdAt`, with an optional `-` prefix for descending |

Any other query parameter name → 400. Every order is tie-broken by `id` ascending.

Response 200:

```json
{
  "data": [ EventResponse, ... ],
  "meta": { "page": 1, "pageSize": 20, "totalCount": 25, "totalPages": 2 }
}
```

A page beyond the last, or no matches, gives `data: []` with correct `meta` (`totalPages` is 0 when
`totalCount` is 0). This holds up to the largest `page` (2 147 483 647): the offset is computed without
overflow, and a page that starts after the last match returns `data: []` without querying for items. Invalid values or unknown parameters → 400 ProblemDetails naming the parameter.

### Update: `PUT /api/v1/events/{id}`

Replaces all editable fields. Request:

```json
{
  "title": "Spring Jazz Night (extended)",
  "description": null,
  "startsAt": "2027-03-01T12:00:00Z",
  "endsAt": "2027-03-01T16:00:00Z",
  "version": 1
}
```

Field rules are the same as for create, plus:
- `version` is required (missing → 400 `errors.version`).
- `startsAt` may keep the event's current start even if it is now in the past, but may not move to
  a different past time.

| Outcome | Status | Body |
|---|---|---|
| Updated | 200 | `{ "data": EventResponse (new version), "meta": {} }` |
| Invalid field(s) or missing version | 400 | ProblemDetails with `errors` |
| Unknown, deleted, other organizer's or malformed `{id}` | 404 | ProblemDetails |
| `version` is not current (stale, resent, or lost a race) | 409 | ProblemDetails, `detail`: "The event was changed by someone else. Fetch it again and retry." |

A repeated identical PUT carries a stale version and gets 409. Stored data doesn't change
(clarification Q1).

### Delete: `DELETE /api/v1/events/{id}`

No body and no version (clarification Q3).

| Outcome | Status | Body |
|---|---|---|
| Deleted (soft) | 204 | none |
| Unknown, already deleted, other organizer's or malformed `{id}` | 404 | ProblemDetails |

### Other methods

Any other method on `/api/v1/events` or `/api/v1/events/{id}` → 405 ProblemDetails with an
`Allow` header listing the supported methods.
