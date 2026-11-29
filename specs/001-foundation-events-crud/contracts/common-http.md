# Contract: Common HTTP behaviour

**Feature**: 001-foundation-events-crud

These rules apply to every endpoint in this feature and every later feature.

## Success envelope (`API-05`, FR-010)

Every 2xx response with a JSON body:

```json
{ "data": <resource | array>, "meta": { ... } }
```

- `meta` is `{}` for single resources and holds `page`, `pageSize`, `totalCount`, `totalPages` for
  lists.
- It is applied by one global filter. Endpoints return plain models.
- Exempt (no envelope): 204, redirects, health endpoints, the OpenAPI document and Swagger UI.

## Error format (`API-06`, `API-07`, FR-011, FR-012)

Every 4xx/5xx response is `application/problem+json`:

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.1",
  "title": "One or more validation errors occurred.",
  "status": 400,
  "detail": "See the errors property for details.",
  "instance": "/api/v1/events",
  "traceId": "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01",
  "correlationId": "0193f1d27c4a7b3e9a513d2f8e6b1c40",
  "errors": { "title": ["Title is required."], "endsAt": ["End must be after start."] }
}
```

| Status | Raised by | Covered case |
|---|---|---|
| 400 | validation filter, domain rules, malformed JSON, invalid query | field errors in `errors` (camelCase keys) |
| 404 | not-found handling, unknown route, malformed ID | includes any path that matches no route |
| 405 | routing | includes an `Allow` header |
| 409 | stale version, concurrency race, DB constraint | |
| 413 | request body limit middleware (`Content-Length` over the limit); Kestrel limit as backstop | |
| 415 | `[Consumes("application/json")]` | |
| 500 | anything unhandled, including the database being unreachable | `title`: "An unexpected error occurred"; outside Development, no exception message, stack trace or SQL. The Api layer can't recognise provider exceptions (`DAT-02`), so an outage is a 500; readiness reports it as 503 |
| 504 | request timeout | |

401, 403, 422 and 429 use the same format when features 002 and 004 introduce them.

### Model-binding errors

Malformed or empty JSON and a timestamp without an offset fail before the validation filter runs.
They return the same 400 ValidationProblemDetails shape, with `traceId` and `correlationId`:

- A field error uses the field's camelCase name: `errors.startsAt`, never the JSON path `$.startsAt`.
- A body that is missing or can't be parsed is reported under `errors.body`.
- The framework's argument-level "field is required" message (key `""` or the argument name, such
  as `request`) is never returned.

Each failure is logged **exactly once**, with its correlation ID: Warning for 4xx, Error for 5xx.

## Headers

| Header | Direction | Rule |
|---|---|---|
| `X-Correlation-ID` | request (optional) | If valid (≤ 128 chars, `[A-Za-z0-9._:-]`), it is used as is. Otherwise a new one is generated. |
| `X-Correlation-ID` | response | Always present. Equals the request value or the generated one. |
| `api-supported-versions` | response | `1.0` on versioned endpoints (`API-02`). |
| `X-Content-Type-Options: nosniff` | response | Every response, including errors from the exception handler. |
| `Cache-Control: no-store` | response | Every `/api/*` response (organizer data), including errors; replaces the exception handler's `no-cache,no-store`. |
| `Strict-Transport-Security` | response | Outside Development only. Plain HTTP is redirected to HTTPS. |
| `Location` | response | On 201. |
| `Allow` | response | On 405. |

## Limits (`API-13`, clarification Q5)

| Limit | Setting | Default | Over the limit |
|---|---|---|---|
| Max request body | `RequestLimits:MaxRequestBodySizeBytes` | 1 048 576 (1 MB) | 413 ProblemDetails |
| Request timeout | `RequestLimits:TimeoutSeconds` | 30 | 504 ProblemDetails |

Defaults apply to every endpoint. An endpoint may override them with `[RequestSizeLimit]` /
`[RequestTimeout]`.

## Health (`OBS-04`, FR-006)

| Endpoint | Checks | Healthy | Unhealthy |
|---|---|---|---|
| `GET /health/live` | none (process only) | 200 `Healthy` | — |
| `GET /health/ready` | database (5 s timeout) | 200 `Healthy` | 503 `Unhealthy` |

Callers from `HealthChecks:InternalNetworks` (default: loopback) get a JSON body with each check's
status, duration and error description. Everyone else gets only the plain status text. These
endpoints use no envelope and no `/api/v1` prefix.

## API documentation (`API-03`, FR-018)

| Path | Content | Available when |
|---|---|---|
| `/swagger` | Swagger UI with a version drop-down (`v1`) | Development, or `ApiDocs:Enabled=true` |
| `/swagger/v1/swagger.json` | OpenAPI document for v1, including the ProblemDetails responses and a `Bearer` security scheme (defined, not yet applied) | same |

No domain entity type appears in the schemas (`API-08`). Only `*Request` / `*Response` /
`Envelope` / `ProblemDetails` types do.
