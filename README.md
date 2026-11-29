# Acme.Ticketing API

Backend API for **Acme.Ticketing**, a multi-tenant event ticketing service. Organizers create events
and sell tickets, attendees buy them, and door staff check attendees in.

The API is an ASP.NET Core 10 Web API built with Clean Architecture. Feature 001 provides the
foundation (settings, error format, logging, tracing, health, CI, container image) and **Events**,
the reference create/read/list/update/delete resource.

The backend lives in [`backend/`](backend). The frontend apps (organizer portal, storefront, check-in)
will live in `web/` from feature 008. Shared files stay at the root: `docker-compose.yml`,
`.env.example`, `.github/`, `docs/` and `specs/`.

Specifications live in [`specs/`](specs/). The decisions behind the code are in
[configuration.md](configuration.md), [backend-scaffold-checklist.md](backend-scaffold-checklist.md)
and [docs/architecture.md](docs/architecture.md).

## Prerequisites

| Tool | Version | Notes |
|---|---|---|
| .NET SDK | 10.0 (feature band pinned in [backend/global.json](backend/global.json)) | `dotnet --list-sdks` must show a `10.0.x` SDK |
| Docker | Docker Desktop (Windows/macOS) or Docker Engine (Linux) | Runs PostgreSQL locally and the integration tests |
| Git | any recent version | |

## Getting started

From a fresh clone to a running, ready service:

```bash
git config core.hooksPath .githooks          # enables the commit-message check
cp .env.example .env                          # then set POSTGRES_PASSWORD in .env
docker compose up -d                          # starts only PostgreSQL
cd backend                                    # every dotnet command below runs from backend/
dotnet tool restore                           # dotnet-ef and reportgenerator

dotnet user-secrets set "Database:ConnectionString" \
  "Host=localhost;Port=5432;Database=acme_ticketing;Username=acme;Password=<from .env>;Timeout=5" \
  --project src/Acme.Ticketing.Api

dotnet run --project src/Acme.Ticketing.Api   # Development: applies migrations and seeds sample events
```

`Timeout=5` makes a lost database show up on `/health/ready` within seconds.

| URL | What |
|---|---|
| <http://localhost:5080/health/live> | Liveness: `200 Healthy` while the process runs |
| <http://localhost:5080/health/ready> | Readiness: `200` when the database is reachable, `503` when not |
| <http://localhost:5080/swagger> | Swagger UI (Development, or `ApiDocs:Enabled=true`) |
| <http://localhost:5080/swagger/v1/swagger.json> | OpenAPI document for v1 |
| <http://localhost:5080/api/v1/events> | Events API |

[backend/src/Acme.Ticketing.Api/Acme.Ticketing.Api.http](backend/src/Acme.Ticketing.Api/Acme.Ticketing.Api.http) has a
request for every endpoint and error case. Timestamps in query strings must be URL-encoded (`+` is `%2B`).

## Build, test and checks

These are the commands CI runs ([.github/workflows/ci.yml](.github/workflows/ci.yml)), from `backend/`:

```bash
dotnet restore --locked-mode
dotnet format --verify-no-changes
dotnet build -c Release                                  # warnings are errors: must report 0 warnings
dotnet test -c Release --filter "Category!=Performance" --collect:"XPlat Code Coverage" --results-directory TestResults
dotnet reportgenerator -reports:"TestResults/**/coverage.cobertura.xml" -targetdir:coverage-report \
  -reporttypes:"Html;JsonSummary" -assemblyfilters:"+Acme.Ticketing.Domain;+Acme.Ticketing.Application"
dotnet ef migrations has-pending-model-changes --project src/Acme.Ticketing.Infrastructure --startup-project src/Acme.Ticketing.Api
docker build -f Dockerfile -t acme-ticketing-api:local ..            # context is the repository root
docker inspect --format '{{.Config.User}}' acme-ticketing-api:local   # must be a non-root user
```

CI fails below 80 % line coverage of Domain + Application (`backend/coverage-report/Summary.json`).

The performance test (10 000 events, p95 under 1 s) targets a developer machine and is excluded from CI.
Run it locally:

```bash
dotnet test tests/Acme.Ticketing.IntegrationTests -c Release --filter "Category=Performance" --logger "console;verbosity=normal"
```

Integration tests start PostgreSQL in Docker with Testcontainers, so Docker must be running.

### Migrations

```bash
dotnet ef migrations add <Name> --project src/Acme.Ticketing.Infrastructure --startup-project src/Acme.Ticketing.Api
dotnet ef database update --project src/Acme.Ticketing.Infrastructure --startup-project src/Acme.Ticketing.Api --connection "<connection string>"
dotnet ef migrations bundle --project src/Acme.Ticketing.Infrastructure --startup-project src/Acme.Ticketing.Api --output efbundle
```

Building a bundle restores the projects for your machine's runtime and records it in the
`packages.lock.json` files. Don't commit that change: run `git checkout -- "*packages.lock.json"`
afterwards, or the locked restore in CI and in the Dockerfile fails with `NU1004`.

Development applies pending migrations at startup (`Database:ApplyMigrationsOnStartup=true` in
`appsettings.Development.json`). Production refuses to start with that setting on: deployments run the
migration bundle instead.

## Logs and traces

Development writes readable text logs. Every other environment writes one JSON object per line with
`@t`, `@l`, `@m`, `TraceId`, `CorrelationId`, `Environment`, `Version` and `UserId`. The JSON comes
from a `Serilog.Expressions` template (`LoggingSetup.JsonTemplate`) instead of the compact JSON
formatter, because compact JSON leaves out `@l` for Information and every line needs a level. This line is
from the container image running with `ASPNETCORE_ENVIRONMENT=Staging`, after
`curl -H "X-Correlation-ID: demo-123" http://localhost:5081/api/v1/nope`:

```json
{"@t":"2026-11-29T14:45:34.4000642+00:00","@l":"Warning","@m":"Request GET /api/v1/nope failed with 404","TraceId":"0f5524dcfd54f8b0a7a2398b4f3c8a18","SpanId":"fb6275b82e918404","Method":"GET","Path":"/api/v1/nope","StatusCode":404,"EventId":{"Id":1471162523,"Name":"LogClientErrorResponse"},"SourceContext":"Acme.Ticketing.Api.Middleware.ErrorResponseLoggingMiddleware","RequestId":"0HNQE4TM8V1GI:00000001","RequestPath":"/api/v1/nope","ConnectionId":"0HNQE4TM8V1GI","CorrelationId":"demo-123","Environment":"Staging","Version":"0.1.0+ddce4142b5477ce3407cbbb40e3b02f9eca67945","UserId":"system"}
```

Each failed request has exactly one Warning (4xx) or Error (5xx) line plus one Information access
line, both with the same `CorrelationId`. Values of properties named in `Logging:Masking:PropertyNames`
are written as `***`. Request and response bodies are never logged.

To view traces locally:

```bash
docker compose --profile tracing up -d          # from the root: adds the Aspire dashboard (OTLP 4317, UI 18888)
cd backend
OpenTelemetry__OtlpEndpoint=http://localhost:4317 dotnet run --project src/Acme.Ticketing.Api
curl http://localhost:5080/api/v1/events/0193f1d2-5eed-7000-8000-000000000001
```

Open <http://localhost:18888>: the trace shows the HTTP server span with a child PostgreSQL span.
Without `OpenTelemetry:OtlpEndpoint` nothing is exported.

## Configuration

All settings are bound to typed options and validated at startup. A missing or invalid value stops the
service with a message that names the key. Environment variables use `__` as the separator
(`Database__ConnectionString`).

| Key | Default | Rules | Secret |
|---|---|---|---|
| `Database:Provider` | `PostgreSql` | only `PostgreSql` is supported | no |
| `Database:ConnectionString` | — (required) | non-empty | **yes**: user secrets locally, a secret store when deployed |
| `Database:ApplyMigrationsOnStartup` | `false` (`true` in Development) | must be `false` in Production | no |
| `Tenancy:DefaultTenantId` | value in `appsettings.json` | non-empty GUID | no |
| `RequestLimits:MaxRequestBodySizeBytes` | `1048576` | 1 024 – 104 857 600 | no |
| `RequestLimits:TimeoutSeconds` | `30` | 1 – 300 | no |
| `ApiDocs:Enabled` | `false` (docs are always on in Development) | — | no |
| `OpenTelemetry:OtlpEndpoint` | — (export off) | absolute http(s) URI | no |
| `OpenTelemetry:ServiceName` | `acme-ticketing-api` | non-empty | no |
| `HealthChecks:InternalNetworks` | `127.0.0.1/32`, `::1/128` | valid CIDR | no |
| `ForwardedHeaders:Enabled` | `false` | — | no |
| `ForwardedHeaders:KnownNetworks` | — | valid CIDR; required when `ForwardedHeaders:Enabled` is `true` (only these proxies may set the client address and scheme) | no |
| `HttpsRedirection:HttpsPort` | — | 1 – 65 535 | no |
| `Logging:Masking:PropertyNames` | Password, Secret, Token, Authorization, Cookie, Email, Phone, CardNumber | — | no |
| `Serilog:*` | set in code | overrides allowed | no |

Docker Compose reads `POSTGRES_USER`, `POSTGRES_PASSWORD`, `POSTGRES_DB` and `POSTGRES_PORT` from
`.env`. No secret is stored in source, `appsettings*.json` or the Dockerfile.

## Project structure

```text
backend/
  Acme.Ticketing.slnx, global.json, Directory.Build.props, Directory.Packages.props, .config/, Dockerfile
  src/
    Acme.Ticketing.Domain/          entities and their rules; no framework or database references
    Acme.Ticketing.Application/     use cases (EventService), commands, responses, abstractions
    Acme.Ticketing.Infrastructure/  EF Core + PostgreSQL, migrations, tenancy, interceptors, seeding
    Acme.Ticketing.Api/             controllers, request DTOs + validators, middleware, observability
  tests/
    Acme.Ticketing.UnitTests/         domain rules and services (NSubstitute, FakeTimeProvider)
    Acme.Ticketing.IntegrationTests/  the API against PostgreSQL in Docker (Testcontainers, Respawn)
    Acme.Ticketing.ArchitectureTests/ layer dependency rules and the Program.cs composition root
web/                                frontend apps (from feature 008)
docs/                               architecture, ADRs, compliance report
specs/                              Spec Kit feature specs, plans and tasks
docker-compose.yml, .env.example    local dependencies shared by backend and frontend
```

### Dependency direction

```text
Api ──► Application ──► Domain
 │            ▲
 └──► Infrastructure ──┘   (Infrastructure → Application, Domain)
```

- Domain references nothing else. Application references only Domain.
- Infrastructure implements Application's interfaces (repositories, unit of work, tenant, current user).
- Api references Infrastructure **only** from `Program.cs`, to call `AddInfrastructure`.
- Each layer has one composition root (`AddApplication`, `AddInfrastructure`, `AddApi`/`UseApi`), and
  `Program.cs` only calls those. The architecture tests enforce all of this.

### Naming conventions

- Projects and namespaces: `Acme.Ticketing.<Layer>[.<Folder>]`, matching the folder path.
- Types, methods and properties: PascalCase. Interfaces: `I` prefix. Private fields: `_camelCase`.
- HTTP contract types: `<Action><Resource>Request` (Api), `<Action><Resource>Command` /
  `List<Resource>Query` / `<Resource>Response` (Application).
- URLs: `/api/v{version}/<plural-kebab-case-resource>`; JSON properties are camelCase.
- Tables and columns: snake_case (`events.starts_at`); constraints and indexes `pk_`, `ck_`, `ix_`.
- Tests: `<Behaviour>_<condition>_<result>` method names, one test class per behaviour area.

## Commit messages

`<type>: <summary>` with `- ` detail lines; see [CLAUDE.md](CLAUDE.md). The hook in
[.githooks/commit-msg](.githooks/commit-msg) enforces it once `core.hooksPath` is set.
