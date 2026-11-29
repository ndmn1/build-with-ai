# Quickstart: validating Foundation + Events CRUD

**Feature**: 001-foundation-events-crud

This guide shows that the feature works end to end once it's implemented. Contract details are
in [contracts/](contracts/), and entity rules are in [data-model.md](data-model.md).

## Prerequisites

- .NET 10 SDK (the version pinned in `global.json`)
- Docker (Docker Desktop on Windows/macOS), for Compose and Testcontainers
- Git, plus `curl` or any HTTP client

## 1. Fresh clone to "ready" (US1, SC-001: under 15 minutes)

```bash
git clone <repo> && cd <repo>
git config core.hooksPath .githooks
cp .env.example .env                  # set POSTGRES_PASSWORD
docker compose up -d                  # starts only PostgreSQL
dotnet user-secrets set "Database:ConnectionString" \
  "Host=localhost;Port=5432;Database=acme_ticketing;Username=acme;Password=<from .env>;Timeout=5" \
  --project src/Acme.Ticketing.Api
dotnet run --project src/Acme.Ticketing.Api   # Development: applies migrations, seeds sample events
```

Expected:

| Check | Command | Result |
|---|---|---|
| Only the database started | `docker compose ps` | one service: `postgres` |
| Alive | `curl -i http://localhost:5080/health/live` | `200 Healthy` |
| Ready | `curl -i http://localhost:5080/health/ready` | `200 Healthy` |
| Docs | open `http://localhost:5080/swagger` | v1 selectable; 5 event operations listed with their error responses |

## 2. Fail-fast settings (US1-4, FR-004)

Remove the connection string (`dotnet user-secrets remove "Database:ConnectionString" --project
src/Acme.Ticketing.Api`) and run the service. It must exit at startup with a message naming
`Database:ConnectionString`. Restore the secret afterwards.

## 3. Readiness follows the database (US1-3, SC-007)

```bash
docker compose stop postgres     # within 10 s: /health/ready → 503, /health/live → 200
docker compose start postgres    # within 10 s: /health/ready → 200, no service restart
```

## 4. Events CRUD walk-through (US2–US5)

Use `src/Acme.Ticketing.Api/Acme.Ticketing.Api.http` (committed request file), or run these in order:

| Step | Request | Expected |
|---|---|---|
| Create | `POST /api/v1/events` with a future `startsAt` in `+07:00` | 201, `Location`, `data.startsAt` is the same moment in `Z` |
| Fetch | `GET` the `Location` URL | 200, same fields, `version: 1`, `createdBy: "system"` |
| Invalid create | title `"  "`, `endsAt` before `startsAt` | 400, `errors.title` and `errors.endsAt` |
| No offset | `startsAt: "2027-03-01T19:00:00"` | 400, `errors.startsAt` |
| List | `GET /api/v1/events?pageSize=5&sort=-startsAt` | 200, `meta.page=1`, `meta.pageSize=5` |
| Bad list | `GET /api/v1/events?pageSize=500` / `?sort=password` / `?foo=1` | 400 each, naming the parameter |
| Update | `PUT /api/v1/events/{id}` with `version: 1` | 200, `version: 2`, `updatedAt` changed |
| Stale update | repeat the same `PUT` with `version: 1` | 409, nothing changed |
| Delete | `DELETE /api/v1/events/{id}` | 204, no body |
| After delete | `GET`, `PUT`, `DELETE` same ID; list | 404 each; event absent from list and `totalCount` |

Check the soft-deleted row is still in the database:
`docker compose exec postgres psql -U acme -d acme_ticketing -c "select id, is_deleted, deleted_at, deleted_by from events where is_deleted"`.

## 5. Errors and correlation (US6)

| Step | Request | Expected |
|---|---|---|
| Caller ID | any request with `X-Correlation-ID: demo-123` | response header `X-Correlation-ID: demo-123`; every log line for it has `CorrelationId=demo-123` |
| Generated ID | request without the header | response has a generated `X-Correlation-ID` |
| Unknown route | `GET /api/v1/nope` | 404 ProblemDetails with `traceId` and `correlationId` |
| Wrong method | `PATCH /api/v1/events` | 405 ProblemDetails with an `Allow` header |
| Wrong media type | `POST /api/v1/events` with `text/plain` | 415 ProblemDetails |
| Too large | `POST` with a body over 1 MB | 413 ProblemDetails |
| Headers | any `/api/v1` response | `X-Content-Type-Options: nosniff`, `Cache-Control: no-store` |

JSON log format outside Development: run with `ASPNETCORE_ENVIRONMENT=Staging`, plus
`ApiDocs:Enabled=false` and the connection string as an environment variable. Each line must be
JSON containing `@t`, `@l`, `@m`, `CorrelationId`, `TraceId`, `Environment`, `Version`, `UserId`.
The README shows a sample line (`OBS-03`).

## 6. Trace export (US6-6, OBS-05)

```bash
docker compose --profile tracing up -d       # adds the Aspire dashboard (OTLP on 4317, UI on 18888)
OpenTelemetry__OtlpEndpoint=http://localhost:4317 dotnet run --project src/Acme.Ticketing.Api
```

Call `GET /api/v1/events/{id}`, then open the dashboard. One trace shows the HTTP server span with
a child PostgreSQL span.

## 7. Automated checks (what CI runs)

```bash
dotnet restore --locked-mode
dotnet format --verify-no-changes
dotnet build -c Release                       # must report 0 warnings
dotnet test -c Release --filter "Category!=Performance" --collect:"XPlat Code Coverage"
dotnet ef migrations has-pending-model-changes --project src/Acme.Ticketing.Infrastructure --startup-project src/Acme.Ticketing.Api
docker build -t acme-ticketing-api:local .
docker inspect --format '{{.Config.User}}' acme-ticketing-api:local   # non-root (e.g. "app" / 1654)
```

Expected: all green; domain + application line coverage ≥ 80 % in `coverage-report/Summary.json`.

Negative checks for the "How to verify" steps:

| Item | Do this | Expected |
|---|---|---|
| `TST-05` / SC-008 | add a reference from Domain to EF Core | architecture tests fail; no image built |
| `CB-06` / SC-010 | mis-indent a file | format step fails; no image built |
| `CB-07` / SC-010 | add an unused variable | build fails (warning as error); no image built |
| `OBS-06` | drop a `CancellationToken` argument | build fails (CA2016); no image built |
| `SEC-08` / SC-010 | reference a package version with a known High CVE | `security` job fails; no image built |
| `SEC-08` / SC-010 | commit a file containing a randomly generated, never-valid token in a pattern gitleaks detects (for example a fake AWS access key) | gitleaks step fails; no image built |
| `TST-02` / SC-010 | change an assertion so one unit test fails | test step fails; no image built |

Run these on a scratch branch and delete the branch (locally and on the remote) afterwards, so
the fake secret never reaches `main`.

## 8. Compliance

`docs/compliance-report.md` lists every item that 001 delivers (see plan.md, "Checklist items
delivered") with result, files and tests (`OPS-04`).
