# Implementation Plan: Foundation + Events CRUD

**Branch**: `001-foundation-events-crud` | **Date**: 2026-11-29 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `specs/001-foundation-events-crud/spec.md`

## Summary

Create the `Acme.Ticketing` solution as a Clean Architecture ASP.NET Core Web API on .NET 10 LTS.
It includes every cross-cutting foundation piece that later features rely on: one composition root
per layer, typed and validated settings, the `data + meta` envelope, ProblemDetails from one
central handler, `/api/v1` versioning with Swagger UI, correlation-ID middleware with Serilog JSON
logs and masking, liveness/readiness checks, OpenTelemetry tracing, security headers and request
limits, a GitHub Actions pipeline (format, 0-warning build, tests with coverage gate, vulnerability
and secret scans, then a non-root chiseled container image), and Docker Compose for PostgreSQL.

On top of this sits the reference resource **Events**: create, get, paged/filtered/sorted list,
full-replace update with an optimistic `version` (stale → 409), and soft delete. Every query is
scoped to the current organizer by an EF Core named query filter on `TenantId`. In 001 the
organizer is a configured default, and feature 002 only swaps the `ITenantContext` /
`ICurrentUser` implementations. Technical decisions and alternatives are in
[research.md](research.md).

## Technical Context

**Language/Version**: C# 14 / .NET 10 (LTS), SDK pinned in `global.json` (`10.0.100`, `rollForward: latestFeature`)

**Primary Dependencies**: ASP.NET Core 10 (controllers), Asp.Versioning.Mvc (+ApiExplorer), Swashbuckle.AspNetCore, FluentValidation (+DependencyInjectionExtensions), Riok.Mapperly, EF Core 10 + Npgsql.EntityFrameworkCore.PostgreSQL + EFCore.NamingConventions, Serilog.AspNetCore (+ Serilog.Expressions for the JSON line template, research R12), OpenTelemetry (.Extensions.Hosting, .Instrumentation.AspNetCore/.Http/.Runtime, .Exporter.OpenTelemetryProtocol, Npgsql.OpenTelemetry), Microsoft.Extensions.Diagnostics.HealthChecks.EntityFrameworkCore

**Storage**: PostgreSQL 18 (provider chosen by configuration; only PostgreSQL implemented in 001), via EF Core migrations

**Testing**: xUnit v3, NSubstitute, Shouldly, Microsoft.Extensions.TimeProvider.Testing, Microsoft.AspNetCore.Mvc.Testing, Testcontainers.PostgreSql, Respawn, TngTech.ArchUnitNET, coverlet.collector + ReportGenerator

**Target Platform**: Linux container (`mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled`); developers on Windows/macOS/Linux with Docker

**Project Type**: Web service (REST API), single backend solution

**Performance Goals**: with 10 000 events stored, p95 < 1 s for list and get on a developer machine (SC-005); readiness reflects database loss and recovery within 10 s (SC-007)

**Constraints**: 0 build warnings (warnings as errors, nullable, analyzers); max request body 1 MB, request timeout 30 s (configurable); no secrets in source or images; Domain has no framework or database references; schema changes only through migrations, never auto-applied in Production

**Scale/Scope**: 1 resource (Events), 5 endpoints + 2 health endpoints, 4 src projects, 3 test projects; 43 checklist items delivered fully or partially (table below)

No `NEEDS CLARIFICATION` remains. All open choices are resolved in [research.md](research.md).

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Principle | How this plan complies | Status |
|---|---|---|
| **I. Clean Architecture & One Composition Root** | Projects `Acme.Ticketing.Domain/.Application/.Infrastructure/.Api`. Dependencies Api → Application → Domain, and Infrastructure → Application, Domain. Api references Infrastructure **only** from `Program.cs` to call `AddInfrastructure`. `AddApplication()`, `AddInfrastructure(config)`, `AddApi(builder)` and `UseApi(app)` are the only calls in `Program.cs` (`CB-03`). Mapperly for request DTO → command and entity → response; command → entity through `Event.Create` / `event.Update` (`A03`, `API-08`, constitution v1.1.0). Provider code (Npgsql, its tracing) only in Infrastructure (`DAT-02`). ArchUnitNET tests plus a `Program.cs` source test enforce this (`TST-05`). README documents structure, dependency direction and naming (`CB-02`). | ✅ |
| **II. Tenant Isolation** | `TenantId` on every tenant-owned entity, named EF Core query filter `Tenant` on `ITenantContext.TenantId`, stamped by an interceptor, never read from body, route, query or headers. Another organizer's event → 404 (FR-023). The *source* of the tenant is a configured default until 002 adds token claims (spec FR-022, FR-040). `TST-04` (401/403/404 matrix) needs auth and is in 002. | ✅ (staged per roadmap; see Complexity Tracking) |
| **III. Secure by Default** | No secrets in source, appsettings or the Dockerfile. User secrets + `.env` (git-ignored) + `.env.example` (`CB-05`). Masking policy, no body logging (`SEC-05`). CI vulnerability + secret scan, High/Critical fail (`SEC-08`). HTTPS redirect + HSTS outside Development, `nosniff`, `no-store` on `/api/*`, 1 MB / 30 s limits (`API-13`). Authentication (`SEC-01`, `SEC-02`), rate limiting (`API-11`) and CORS (`API-12`) are in feature 002 by roadmap. | ⚠️ Endpoints are anonymous until 002: justified in Complexity Tracking |
| **IV. Audit Trail & Data Integrity** | Base `Entity` with UUID v7, CreatedAt/By, UpdatedAt/By (interceptor) and a `Version` concurrency token. Stale update → 409 (`DAT-04`). Soft delete for Events, hidden by a named filter (`D05`). `IRepository<T>` + `IUnitOfWork` with `CancellationToken` (`DAT-01`). PK, check constraint, max lengths and indexes in mappings and the initial migration. Constraint violation → 409 (`DAT-05`). Migrations in source, not auto-applied in Production (validated) (`DAT-03`). Idempotent dev seeder in Development/Testing only (`DAT-06`). The action audit trail (`SEC-07`) is in 002. | ✅ |
| **V. Uniform API Contract** | `/api/v1/events`, kebab-case plural, no verbs (`API-02`, `API-14`). 201 + `Location`, 204, 405 + `Allow`, PUT/DELETE idempotent in effect (`API-15`). One envelope filter (`API-05`). ProblemDetails with `traceId` + `correlationId` for 400/404/405/409/413/415/500/504 (`API-06`). One `IExceptionHandler`, logs once, safe body outside Development (`API-07`). FluentValidation filter before actions + domain rules (`API-04`). Offset paging 20/100, ID tie-break, allow-listed filter/sort, unknown → 400 (`API-09`). Swagger UI per version, `Bearer` scheme placeholder, off in Production unless enabled (`API-03`). Events is the reference CRUD (`API-01`). Idempotency keys (`API-10`) are in 004. | ✅ |
| **VI. Observable & Resilient Operations** | `ILogger<T>` with message templates only, Serilog configured once (`OBS-01`). `X-Correlation-ID` middleware → log scope, response header, ProblemDetails, outbound handler (`OBS-02`). JSON logs outside Development with the required fields and framework noise at Warning (`OBS-03`). `/health/live` and `/health/ready`, details only for internal networks (`OBS-04`). OpenTelemetry HTTP + DB spans, OTLP exporter from settings (`OBS-05`). CA2016 as error, 30 s shutdown timeout (`OBS-06`). Background worker (`INT-01`) and external client (`INT-03`) are in later features. | ✅ |
| **VII. Verified Quality & Delivery** | `global.json` and README commands (`CB-01`). Typed options with `ValidateOnStart` (`CB-04`). `.editorconfig` + `dotnet format --verify-no-changes` (`CB-06`). `Directory.Build.props`: nullable, `AnalysisLevel latest-recommended`, warnings as errors (`CB-07`). `Directory.Packages.props` + lock files, `--locked-mode` (`CB-08`). xUnit + NSubstitute unit tests (`TST-01`). Coverage artifact and an 80 % gate on Domain + Application (`TST-02`). Testcontainers integration tests for CRUD, error format and migrations (`TST-03`; authentication cases arrive with 002). Compose starts only PostgreSQL by default (`DEL-01`). Multi-stage, chiseled, non-root image tagged with the SHA after build + tests + scans (`DEL-02`). README + `docs/architecture.md` with diagram and ADRs (`DEL-05`). `docs/compliance-report.md` created and updated (`OPS-04`). | ✅ |
| **VIII. Frontend Apps** | N/A: backend-only feature. The repository layout leaves `web/` free for features 008–010, and the API contract here (envelope, ProblemDetails, OpenAPI document) is what the generated frontend client will consume. | N/A |
| **Stack table** | Every technology above comes from the Effective Answers. Libraries not named in configuration (Swashbuckle for `API05`, ArchUnitNET for `T04.ARCH`, Shouldly, Respawn, EFCore.NamingConventions) implement an Effective Answer without replacing one. | ✅ |
| **Phase 2 / 3 deferrals** | No queue, cache, storage, notification, real-time or service-to-service code. Seams are Application interfaces with Infrastructure implementations (research R22). No deploy, smoke tests or OPS runbooks. | ✅ |

**Gate result (pre-research)**: PASS against constitution v1.1.0. The roadmap-sanctioned
staging of authentication and the tenant source until 002 is recorded below.

**Gate result (post-design re-check)**: PASS. [data-model.md](data-model.md) and
[contracts/](contracts/) match the table above: `TenantId` is absent from every request and
response, deletion fields are not exposed, and every error path in the contracts uses
ProblemDetails. No new deviations were introduced in Phase 1.

## Checklist items delivered by this feature

`docs/compliance-report.md` records the evidence. "Partial" means the item's remaining part is
scheduled in a later roadmap feature, and the report says so.

| Area | Items | Notes |
|---|---|---|
| Codebase | CB-01, CB-02, CB-03, CB-04, CB-05, CB-06, CB-07, CB-08 | |
| API | API-01, API-02, API-03, API-04, API-05, API-06, API-07, API-08, API-09, API-13, API-14, API-15 | API-06: 401/403/422/429 shapes are verified when 002/004 add them |
| Security | SEC-05, SEC-08; SEC-06 **partial** | SEC-06: tenant column + filter now, claim source in 002 |
| Data | DAT-01, DAT-02, DAT-03, DAT-04, DAT-05, DAT-06 | |
| Observability | OBS-01, OBS-02, OBS-03, OBS-04, OBS-05, OBS-06 | |
| Testing | TST-01, TST-02, TST-05; TST-03 **partial** | TST-03: authentication integration tests in 002 |
| Delivery | DEL-01, DEL-02; DEL-05 **partial** | DEL-05: README + architecture doc started; completed in 007 |
| Ops | OPS-04 **partial** | Report created now, kept current by every feature |

Not in 001 (by roadmap): API-10 (004), API-11 and API-12 (002), SEC-01, SEC-02, SEC-07 and TST-04
(002), INT-01 (005), INT-03 (004 payment sandbox), SEC-04 and INT-08 (when a deployed environment
or cloud adapter first needs them, by 007 at the latest).

## Project Structure

### Documentation (this feature)

```text
specs/001-foundation-events-crud/
├── spec.md
├── plan.md              # This file
├── research.md          # Phase 0 decisions (R1–R22)
├── data-model.md        # Phase 1 entities, constraints, rules
├── quickstart.md        # Phase 1 validation guide
├── contracts/
│   ├── events-api.md    # Events endpoints v1
│   ├── common-http.md   # Envelope, ProblemDetails, headers, limits, health, docs
│   └── configuration.md # Settings keys and validation
├── checklists/
│   └── requirements.md
└── tasks.md             # Phase 2 (/speckit-tasks; not created here)
```

### Source Code (repository root)

> **Layout:** the backend lives in `backend/`, beside the frontend's `web/`. Paths in this document such as `src/...`, `tests/...`, `global.json` or `Dockerfile` are relative to `backend/` (constitution v1.1.1, `FE03` note).


```text
.github/
├── workflows/ci.yml                 # build-test → security → image
└── dependabot.yml
.config/dotnet-tools.json            # dotnet-ef, reportgenerator (local tools)
global.json
Acme.Ticketing.slnx
Directory.Build.props                # nullable, analyzers, warnings as errors, NuGet audit, lock files
Directory.Packages.props             # central package versions
.editorconfig                        # format rules, CA2016 = error
.gitignore  .dockerignore  .env.example
docker-compose.yml                   # postgres (default); aspire-dashboard (profile: tracing)
Dockerfile                           # multi-stage, chiseled, non-root
README.md
docs/
├── architecture.md                  # diagram + key decisions
├── adr/0001-*.md …                  # one ADR per significant decision from research.md
└── compliance-report.md

src/
├── Acme.Ticketing.Domain/
│   ├── Common/                      # Entity, ITenantOwned, ISoftDeletable, DomainValidationException
│   └── Events/                      # Event (Create/Update rules)
├── Acme.Ticketing.Application/
│   ├── Abstractions/                # IRepository<T>, IUnitOfWork, ITenantContext, ICurrentUser, ICorrelationContext
│   ├── Common/                      # NotFoundException, ConflictException, PagedResult<T>, PageRequest
│   ├── Events/                      # IEventService, EventService, commands/queries, EventResponse, EventMapper, IEventRepository
│   └── DependencyInjection.cs       # AddApplication()
├── Acme.Ticketing.Infrastructure/
│   ├── Persistence/
│   │   ├── TicketingDbContext.cs
│   │   ├── Configurations/EventConfiguration.cs
│   │   ├── Interceptors/            # audit + version, tenant stamping, soft delete
│   │   ├── Repositories/            # Repository<T>, EventRepository, UnitOfWork
│   │   ├── Migrations/
│   │   ├── DatabaseProviderExtensions.cs
│   │   └── Seeding/DevDataSeeder.cs
│   ├── Tenancy/                     # ConfiguredTenantContext, SystemCurrentUser
│   ├── Options/                     # DatabaseOptions, TenancyOptions
│   └── DependencyInjection.cs       # AddInfrastructure(configuration)
└── Acme.Ticketing.Api/
    ├── Program.cs                   # only Add*/Use* layer calls
    ├── Controllers/V1/EventsController.cs
    ├── Contracts/Events/            # CreateEventRequest, UpdateEventRequest, ListEventsRequest + validators
    ├── Mapping/EventsApiMapper.cs
    ├── Infrastructure/              # envelope filter, validation filter, query allow-list filter,
    │                                #   GlobalExceptionHandler, ProblemDetails customisation,
    │                                #   strict DateTimeOffset converter + model binder
    ├── Middleware/                  # CorrelationIdMiddleware, SecurityHeadersMiddleware
    ├── Observability/               # Serilog setup, masking policy, enrichers, OpenTelemetry, health writers
    ├── Options/                     # RequestLimits, ApiDocs, OpenTelemetry, HealthChecks, LoggingMask
    ├── OpenApi/                     # Swagger setup, ProblemDetails operation filter
    ├── DependencyInjection.cs       # AddApi(builder), UseApi(app)
    ├── appsettings.json / appsettings.Development.json
    └── Acme.Ticketing.Api.http

tests/
├── Acme.Ticketing.UnitTests/        # Domain/Events, Application/Events (NSubstitute, FakeTimeProvider)
├── Acme.Ticketing.IntegrationTests/ # ApiFactory (WebApplicationFactory + PostgreSQL container),
│                                    #   Events CRUD, list, concurrency, errors, headers, health,
│                                    #   correlation/logging, tracing, migrations, seeder, performance
└── Acme.Ticketing.ArchitectureTests/# layer rules, Program.cs composition-root rule
```

**Structure Decision**: A single backend solution with the four Clean Architecture projects that
the constitution names (`P02`, `A01`), and three test projects split by kind, so CI can report
unit coverage separately and the architecture rules run fast. Request DTOs and their validators
sit in Api (the HTTP boundary), commands and response models in Application, and invariants in
Domain.

## Key design notes

- **Request flow**: `CorrelationIdMiddleware` → security headers (set in `OnStarting`, so they
  survive the exception handler clearing headers) → Serilog request logging → error response
  logging → exception handler → status code pages → HSTS/HTTPS (non-Development) → routing →
  request body limit → request timeouts (both after routing, so per-endpoint `[RequestSizeLimit]`
  / `[RequestTimeout]` can override the defaults) → controllers (validation filter → action →
  envelope filter).
- **Update concurrency** (research R7): load → compare `version` (mismatch → 409) → domain
  `Update` → set the token's original value → save. `DbUpdateConcurrencyException` → 409. Both a
  resent request and the loser of a race get 409.
- **Delete**: load (filters hide deleted/foreign rows → 404) → `Remove` → the interceptor converts
  it to a soft delete and increments `Version`.
- **Timestamps** (R5): strict offset-required parsing at the boundary; UTC and microseconds in the
  domain; always written with `Z`.
- **Feature 002 swap points**: `ITenantContext`, `ICurrentUser` (Infrastructure implementations),
  the `Bearer` scheme in OpenAPI (apply to operations), and the authentication/authorization
  middleware slot in `UseApi`.

## Complexity Tracking

| Violation | Why Needed | Simpler Alternative Rejected Because |
|---|---|---|
| Endpoints are anonymous in 001 (constitution III: "every endpoint MUST require authentication") | The constitution's own roadmap puts authentication, authorization and tenants in feature 002. The spec (FR-022, Assumptions) fixes 001 to one configured organizer and a system actor. Mitigations: tenant filter and claim-free tenant source already in place, no deployment before 002, Swagger off outside Development. | Pulling auth into 001 contradicts the agreed roadmap and spec scope and doubles the feature. Requiring a dummy token now would give false security and be replaced in 002 anyway. |
| Tenant source is configuration, not a validated token claim (constitution II) | Same roadmap reason. The isolation mechanism (column, named filter, interceptor, 404 for foreign rows) is complete and tested now, and only `ITenantContext` changes in 002 (FR-040). | A fake claims principal in 001 adds code that 002 deletes, and tests nothing that the filter tests don't already cover. |
