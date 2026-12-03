# Contract: Venues API v1

**Feature**: 003-venues-ticket-types

Code-first (`API09`): the generated `/swagger/v1/swagger.json` is the published contract, and this
file is the design it must match. Envelope, errors, headers and limits:
[001 common-http.md](../../001-foundation-events-crud/contracts/common-http.md). Credential,
order of checks, 401/403/429: [002 security-http.md](../../002-tenancy-auth-audit/contracts/security-http.md).
Permissions: [permissions-and-audit.md](permissions-and-audit.md).

Base path: `/api/v1/venues`. JSON property names are camelCase. Timestamps are UTC with `Z`.

## Resource: `VenueResponse`

```json
{
  "id": "0193f3b0-2a1b-7c3d-8e4f-5a6b7c8d9e01",
  "name": "Riverside Hall",
  "addressLine1": "Uferstraße 12",
  "addressLine2": null,
  "city": "Berlin",
  "region": null,
  "postalCode": "10115",
  "country": "DE",
  "timeZone": "Europe/Berlin",
  "capacity": 800,
  "version": 1,
  "createdAt": "2026-12-02T09:00:00.123456Z",
  "createdBy": "ada",
  "updatedAt": "2026-12-02T09:00:00.123456Z",
  "updatedBy": "ada"
}
```

The organizer is never in the response.

## Create: `POST /api/v1/venues`

Permission `venues:write`. Request:

```json
{
  "name": "Riverside Hall",
  "addressLine1": "Uferstraße 12",
  "city": "Berlin",
  "postalCode": "10115",
  "country": "de",
  "timeZone": "europe/berlin",
  "capacity": 800
}
```

| Field | Rules |
|---|---|
| `name` | required; trimmed; 1–200; unique in the organizer ignoring case |
| `addressLine1` | required; trimmed; 1–200 |
| `addressLine2` | optional; ≤ 200; blank → `null` |
| `city` | required; trimmed; 1–100 |
| `region` | optional; ≤ 100; blank → `null` |
| `postalCode` | optional; ≤ 20; blank → `null` |
| `country` | required; ISO 3166-1 alpha-2, any case; returned upper-case |
| `timeZone` | required; IANA time zone ID, any case; returned in canonical spelling |
| `capacity` | required; integer 1–1 000 000 |

Other properties (`id`, `version`, `tenantId`, …) are ignored.

| Outcome | Status | Body | Headers |
|---|---|---|---|
| Created | 201 | `{ "data": VenueResponse, "meta": {} }` | `Location: /api/v1/venues/{id}` |
| Invalid field(s) | 400 | ProblemDetails with `errors` (one key per field) | |
| Name already used (also when two requests race) | 409 | ProblemDetails, `detail`: "A venue with this name already exists." | |

## Get: `GET /api/v1/venues/{id}`

Permission `venues:read`.

| Outcome | Status | Body |
|---|---|---|
| Found | 200 | `{ "data": VenueResponse, "meta": {} }` |
| Unknown, deleted, other organizer's or malformed `{id}` | 404 | ProblemDetails |

## List: `GET /api/v1/venues`

Permission `venues:read`.

| Query parameter | Type | Default | Rules |
|---|---|---|---|
| `page` | int | 1 | ≥ 1 |
| `pageSize` | int | 20 | 1–100 |
| `name` | string | — | case-insensitive "contains"; trimmed; ≤ 200 |
| `city` | string | — | case-insensitive exact match; trimmed; ≤ 100 |
| `country` | string | — | two-letter code, any case |
| `sort` | string | `name` | `name`, `city` or `createdAt`, optional `-` prefix for descending |

Any other parameter → 400 naming it. Every order is tie-broken by `id` ascending.

```json
{ "data": [ VenueResponse, ... ], "meta": { "page": 1, "pageSize": 20, "totalCount": 3, "totalPages": 1 } }
```

A page beyond the last returns `data: []` with correct `meta`.

## Update: `PUT /api/v1/venues/{id}`

Permission `venues:write`. Replaces every field. Request: the create body plus `"version": <last read>`.

| Outcome | Status | Body |
|---|---|---|
| Updated | 200 | `{ "data": VenueResponse (new version), "meta": {} }` |
| Invalid field(s), missing `version` | 400 | ProblemDetails with `errors` |
| Capacity below the tickets offered by a current event at the venue | 400 | `errors.capacity`: "2 event(s) at this venue offer more tickets than the new capacity." |
| Unknown, other organizer's or malformed `{id}` | 404 | ProblemDetails |
| Stale `version` | 409 | `detail`: "The venue was changed by someone else. Fetch it again and retry." |
| Name already used by another venue | 409 | `detail`: "A venue with this name already exists." |

An update that changes nothing still returns a new version and writes `venue.updated` with
`changes: []`.

## Delete: `DELETE /api/v1/venues/{id}`

Permission `venues:write`. No body, no version. Permanent.

| Outcome | Status | Body |
|---|---|---|
| Deleted | 204 | none |
| A current (not deleted) event takes place at the venue | 409 | `detail`: "The venue is used by 3 current event(s) and can't be deleted." |
| Unknown, already deleted, other organizer's or malformed `{id}` | 404 | ProblemDetails |

Deleted events that pointed at the venue then show `venue: null`.

## Other methods

Any other method on `/api/v1/venues` or `/api/v1/venues/{id}` → 405 with `Allow`.
