# Contract: Authentication, authorization, rate limiting and CORS

**Feature**: 002-tenancy-auth-audit

This adds to [001 common-http.md](../../001-foundation-events-crud/contracts/common-http.md). Its
envelope, error format, headers, limits and health rules still apply to every endpoint.

## Credential (`SEC-01`, FR-101–FR-103)

Every `/api/v1` operation requires `Authorization: Bearer <JWT>`. Exempt (public): `GET /health/live`,
`GET /health/ready`, and `/swagger` + `/swagger/v1/swagger.json` where docs are enabled.

The token MUST be signed by the configured identity provider, MUST NOT be expired (60 s clock skew),
and MUST name this service in `aud` and the configured issuer in `iss`.

| Claim (default name) | Required | Meaning |
|---|---|---|
| `sub` | yes, 1–100 chars | User identifier. Recorded as `createdBy` / `updatedBy` and as the audit actor. Missing or too long → 401. |
| `name` | no | Display name stored on audit records. |
| `tenant_id` | for organizer operations | Exactly one value, a GUID on the organizer list. Missing, repeated, not a GUID, unknown or suspended → 403. |
| `role` | for organizer operations | Zero or more of `organizer-admin`, `event-manager`, `door-staff`. Others are ignored. |
| `aud`, `iss`, `exp`, `nbf` | as per JWT | Validated. |

Claim names are configurable ([configuration.md](configuration.md)). Email claims are never read.

The organizer is taken **only** from `tenant_id`. Organizer identifiers in headers, query, route or
body are ignored (FR-107). Unknown JSON body fields are ignored as in 001.

## Permissions per operation (`SEC-02`, FR-110, FR-111)

| Operation | Permission | `organizer-admin` | `event-manager` | `door-staff` |
|---|---|---|---|---|
| `GET /api/v1/events` | `events:read` | 200 | 200 | 200 |
| `GET /api/v1/events/{id}` | `events:read` | 200 | 200 | 200 |
| `POST /api/v1/events` | `events:write` | 201 | 201 | 403 |
| `PUT /api/v1/events/{id}` | `events:write` | 200 | 200 | 403 |
| `DELETE /api/v1/events/{id}` | `events:write` | 204 | 204 | 403 |
| `GET /api/v1/audit-records` | `audit:read` | 200 | 403 | 403 |

## Order of checks (FR-112)

| Step | Fails with | Notes |
|---|---|---|
| 1. Credential valid | 401 | Includes `WWW-Authenticate: Bearer` (`error="invalid_token"` if a token was sent and rejected). |
| 2. Rate limit | 429 | Counted per user if step 1 passed, otherwise per network address (see below). |
| 3. Permission + organizer active | 403 | Same response whether the permission is missing or the organizer is unknown or suspended. Decided before any data is read. |
| 4. Request validation | 400 | Only reached with a permission, so validation rules are not shown to callers who lack it. |
| 5. Item belongs to caller's organizer | 404 | Another organizer's item is indistinguishable from a missing one. |
| 6. Business rules, version | 400 / 409 | As in 001. |

## Error responses

401, 403 and 429 use the ProblemDetails format from 001 (`traceId`, `correlationId`,
`Cache-Control: no-store`). Examples:

```json
{ "type": "https://tools.ietf.org/html/rfc9110#section-15.5.2", "title": "Unauthorized", "status": 401,
  "instance": "/api/v1/events", "traceId": "00-…-01", "correlationId": "0193…" }
```

```json
{ "type": "https://tools.ietf.org/html/rfc9110#section-15.5.4", "title": "Forbidden", "status": 403,
  "instance": "/api/v1/events", "traceId": "00-…-01", "correlationId": "0193…" }
```

```json
{ "type": "https://tools.ietf.org/html/rfc6585#section-4", "title": "Too many requests", "status": 429,
  "detail": "Rate limit exceeded. Retry after 37 seconds.", "instance": "/api/v1/events",
  "traceId": "00-…-01", "correlationId": "0193…" }
```

No response body or log line contains the token, its claims or the reason a signature failed.
Each refusal is logged once at Warning with its correlation ID. Refusals write no audit record.

## Rate limiting (`API-11`, FR-119–FR-121)

| Caller | Partition | Default limit | Settings |
|---|---|---|---|
| Valid credential | `user:<sub>` | 100 requests / 60 s | `RateLimiting:Authenticated:*` |
| No credential or rejected credential | `ip:<client address>` | 30 requests / 60 s | `RateLimiting:Anonymous:*` |

- Fixed window, no queue. Over the limit: 429 with `Retry-After: <seconds>` until the window resets.
- The client address is the connection address, or `X-Forwarded-For` only from
  `ForwardedHeaders:KnownNetworks` (001).
- Not limited: `/health/live`, `/health/ready`, CORS preflight requests.
- Counters are per service instance.

## Cross-site browser access (`API-12`, FR-122, FR-123)

| Request | Origin on `Cors:AllowedOrigins` | Origin not on the list |
|---|---|---|
| Preflight `OPTIONS` | 204 with `Access-Control-Allow-Origin: <origin>`, `-Methods: GET, POST, PUT, DELETE`, `-Headers: Authorization, Content-Type, X-Correlation-ID`, `-Max-Age: 600` | 204 with no `Access-Control-*` headers; no authentication, no rate limit, no error log |
| Actual request | `Access-Control-Allow-Origin: <origin>`, `Access-Control-Expose-Headers: X-Correlation-ID, Location, Retry-After, api-supported-versions`, `Vary: Origin` | no `Access-Control-*` headers (the browser blocks reading) |

`Access-Control-Allow-Credentials: true` is sent only when `Cors:AllowCredentials=true`. The default
list is empty: no origin is permitted. Startup fails if the list contains `*` while credentials are
allowed.

## OpenAPI (`API-03`, FR-106)

- The `Bearer` HTTP security scheme (JWT) is **applied** to every operation except the public ones.
- Every protected operation documents 401, 403 and 429 ProblemDetails responses and names its
  permission in the description.
- Swagger UI shows **Authorize**; a pasted token is sent with "Try it out".

## Changes to the events API

Shapes, status codes and rules in [001 events-api.md](../../001-foundation-events-crud/contracts/events-api.md)
are unchanged (FR-126), except:

- every operation needs a credential and the permission above (401 / 403 / 429 added);
- `createdBy` and `updatedBy` carry the caller's `sub` (existing events keep `system`);
- another organizer's event → 404 on get, update and delete, and never appears in a list or its
  `totalCount`.
