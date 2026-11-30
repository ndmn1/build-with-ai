# Compliance report

Status of every backend checklist item in [backend-scaffold-checklist.md](../backend-scaffold-checklist.md)
whose `Applies?` is **Yes** (54 items), as required by `OPS-04`. Each feature updates this report as
items pass their "How to verify" step.

- **Last updated**: 2026-11-29, feature [001-foundation-events-crud](../specs/001-foundation-events-crud/spec.md)
- **Evidence**: local runs on Windows 11, .NET SDK 10.0.404, Docker 28.4, and the GitHub Actions
  `ci` workflow: run on `main` at `89dd9ed` (includes T113, T115–T118) with `build-test`, `security`
  and `image` all successful; the earlier run at `8ae15eb` was also green.

Status values: **Pass** (verified), **Partial** (the 001 part is verified; the rest is scheduled),
**Pending** (scheduled in a later feature).

## Summary

| Status | Count | Items |
|---|---|---|
| Pass | 39 | CB-01–08, API-01–09, API-13–15, SEC-05, SEC-08, DAT-01–06, OBS-01–06, TST-01, TST-02, TST-05, DEL-01, DEL-02 |
| Partial | 4 | SEC-06, TST-03, DEL-05, OPS-04 |
| Pending | 11 | API-10, API-11, API-12, SEC-01, SEC-02, SEC-04, SEC-07, INT-01, INT-03, INT-08, TST-04 (+ the 401/403/422/429 shapes of API-06) |

Not counted: `API-16` (`No`, the API is code-first), Phase 2 deferrals (`SEC-03`, `INT-02`, `INT-04`–`INT-07`)
and Phase 3 deferrals (`TST-06`, `OPS-01`–`OPS-03`).

## Verification results (feature 001)

| Check | Result |
|---|---|
| `dotnet restore --locked-mode` | Pass |
| `dotnet format --verify-no-changes` | Pass (no changes) |
| `dotnet build -c Release` | Pass, 0 warnings, 0 errors |
| Unit tests | 65 passed |
| Architecture tests | 7 passed |
| Integration tests (PostgreSQL 18 in Testcontainers, `Category!=Performance`) | 144 passed |
| Line coverage, Domain + Application (gate 80 %) | **89.4 %** (Application 91.3 %, Domain 86.4 %; 136 of 152 lines), branch 100 % |
| SC-005 performance, 10 000 events, 200 requests each | list p95 **13.3 ms**, get-by-ID p95 **3.1 ms** (target < 1 s) |
| SC-003 concurrency, 50 iterations of two parallel PUTs | exactly one 200 and one 409 every time; final version 2 |
| FR-028 delete concurrency, 50 iterations each (`DeleteConcurrencyTests`) | two parallel DELETEs: one 204 and one 404 every time, version 2; PUT + DELETE: DELETE always 204, event deleted |
| `dotnet ef migrations has-pending-model-changes` | Pass (no changes) |
| `dotnet ef migrations bundle` | Pass |
| `docker build` | Pass, 198 MB; `docker inspect` user = `app` (non-root) |
| Container smoke run (`ASPNETCORE_ENVIRONMENT=Staging`) | `/health/live` 200; 404 ProblemDetails with `traceId`, `correlationId`, `nosniff`, `no-store`; JSON log lines with all required fields |
| gitleaks v8.30.1 over full history | 17 commits scanned locally, no leaks |
| GitHub Actions `ci` on `main` (`89dd9ed`, run 46287171669) | `build-test` success (format, 0-warning build, tests, coverage gate, pending-model check, bundle), `security` success, `image` success |

### Negative checks (SC-010, T111)

Each local check was applied to the working tree, checked, and reverted. The fake-secret check ran in
CI on the scratch branch `scratch/negative-checks` (commit `f489ded`), which was deleted afterwards.
That run shows the gate: `security` failed, `build-test` passed and `image` was **skipped**, because
`image` needs both jobs to succeed. The same `needs: [build-test, security]` rule skips the image for
every failing check below.

| Item | Change | Expected step | Result |
|---|---|---|---|
| `TST-05` / SC-008 | Domain references EF Core (`typeof(DbContext)`) | architecture tests fail | **Fails as expected**: 2 of 7 tests fail |
| `CB-06` | mis-indent `EventMapper.cs` | format check fails | **Fails as expected**: `WHITESPACE` error, exit 2 |
| `CB-07` | unused variable in `EventService` | build fails | **Fails as expected**: `CS0219`, `IDE0059` |
| `OBS-06` | drop `cancellationToken` in `Repository.GetByIdAsync` | build fails | **Fails as expected**: `CA2016` |
| `SEC-08` | reference `System.Text.Json` 8.0.4 (High CVE) | security job fails | **Fails as expected**: restore error `NU1903` |
| `SEC-08` | commit a fake secret (AWS-style key) | gitleaks fails | **Fails as expected in CI**: rule `aws-access-token`, "leaks found: 1", exit code 1; `image` skipped |
| `TST-02` | break one unit test assertion | test step fails | **Fails as expected**: 1 of 50 fails |

### Quickstart walkthrough (T112)

Run by hand by the developer on 2026-11-29 from a fresh clone, following the README; every check was
reported as expected:

| Step | Result |
|---|---|
| §1 Fresh clone to ready | Only `postgres` started; `/health/live` and `/health/ready` 200; Swagger lists v1 with 5 event operations |
| §2 Fail-fast settings | Startup stops with a message naming `Database:ConnectionString` |
| §3 Readiness follows the database | `/health/ready` 503 after stopping PostgreSQL and 200 after starting it, without restarting the service; `/health/live` stayed 200 |
| §4 Events walk-through | Every request in `Acme.Ticketing.Api.http` returned the expected result; the soft-deleted row is still in the database |
| §5 Errors and correlation | As expected; Staging log lines are JSON with all required fields |
| §6 Trace export | Aspire dashboard shows the HTTP span with a child PostgreSQL span |

**Not recorded**: the clone-to-ready time (SC-001, target under 15 minutes) and the exact §3 times
(target within 10 s). The automated `DatabaseOutageTests` check the 10 s target on every CI run.

## Item status

Backend paths are relative to `backend/` (for example `src/...` is `backend/src/...`); `docs/`, `.github/` and `docker-compose.yml` are at the repository root.

### Codebase

| Item | Status | Implementing files | Covering tests / evidence |
|---|---|---|---|
| CB-01 Code base initialized | Pass | `global.json`, `Acme.Ticketing.slnx`, `README.md` | Build and test commands above |
| CB-02 Structure / conventions | Pass | 4 `src` projects, `README.md` (structure, dependency direction, naming), `docs/architecture.md` | `LayerDependencyTests` |
| CB-03 Dependency registration | Pass | `*/DependencyInjection.cs` (one per layer), `src/Acme.Ticketing.Api/Program.cs` | `CompositionRootTests` |
| CB-04 Typed, validated configuration | Pass | `Infrastructure/Options/*`, `Api/Options/*`, `ValidateOnStart` in the composition roots | `StartupValidationTests` (16 cases) |
| CB-05 Secrets outside source (local) | Pass | user secrets (`UserSecretsId`), `.env.example`, `.gitignore`, `appsettings*.json` without secrets | gitleaks scan; `appsettings.json` review |
| CB-06 Code format | Pass | `.editorconfig`, `.gitattributes`, CI `dotnet format --verify-no-changes` | CI run on `main`; negative check above |
| CB-07 Lint check | Pass | `Directory.Build.props` (nullable, `latest-recommended`, warnings as errors, code style in build) | CI run on `main`; negative check above |
| CB-08 Central package management | Pass | `Directory.Packages.props`, `packages.lock.json` files, `--locked-mode` in CI and Dockerfile | Locked restore |

### API

| Item | Status | Implementing files | Covering tests / evidence |
|---|---|---|---|
| API-01 Sample CRUD endpoint | Pass | `Api/Controllers/V1/EventsController.cs`, `Application/Events/*`, `Domain/Events/Event.cs` | `CreateEventTests`, `GetEventTests`, `ListEventsTests`, `UpdateEventTests`, `DeleteEventTests` |
| API-02 API versioning | Pass | `AddApiVersioning` in `Api/DependencyInjection.cs`, route `api/v{version:apiVersion}/events` | `SecurityHeadersTests.Versioned_endpoints_report_supported_versions` |
| API-03 Docs page with versioning | Pass | `Api/OpenApi/SwaggerSetup.cs`, `ProblemDetailsOperationFilter.cs`, `Options/ApiDocsOptions.cs` | `ApiDocsTests`, `EventsOpenApiTests` (every operation documents 400, 404, 405, 409, 413, 415, 500 and 504 as ProblemDetails) |
| API-04 Request validation | Pass | `Api/Infrastructure/ValidationActionFilter.cs`, `Contracts/Events/*Validator`, domain rules in `Event.cs` | `CreateEventTests`, `UpdateEventTests`, `ListEventsTests`, `EventCreateTests`, `EventUpdateTests` |
| API-05 Same success format | Pass | `Api/Infrastructure/Envelope.cs`, `EnvelopeResultFilter.cs` | Envelope assertions in every Events test |
| API-06 Same error format | Pass | `ProblemDetailsSetup.cs`, `GlobalExceptionHandler.cs`, `ModelBindingProblemFactory.cs`, status code pages | `ErrorFormatTests` (400, 404, 405, 409, 413, 415, 500, 504). 401/403/422/429 arrive with 002 and 004 |
| API-07 Central error handler | Pass | `GlobalExceptionHandler.cs`, `ErrorResponseLoggingMiddleware.cs` | `ErrorFormatTests` (logged exactly once; Production 500 hides details), `DatabaseOutageTests` |
| API-08 Mapping between layers | Pass | `Api/Mapping/EventsApiMapper.cs`, `Application/Events/EventMapper.cs` (Mapperly); command → entity via `Event.Create` / `Update` | `EventsOpenApiTests.Only_http_contract_types_appear_in_the_schemas`, `GetEventTests` (no tenant or deletion fields) |
| API-09 Pagination, filtering, sorting | Pass | `ListEventsRequest.cs`, `AllowedQueryParametersAttribute.cs`, `EventRepository.SearchAsync` | `ListEventsTests` (including title + start range + sort in one query with the ID tie-break, and `page=2147483647` returning an empty page instead of an overflow), `PageRequestTests`, `EventServiceListTests`, `EventsPerformanceTests` |
| API-10 Idempotency | Pending | — | Feature 004 |
| API-11 Rate limiting | Pending | — | Feature 002 |
| API-12 CORS | Pending | — | Feature 002 |
| API-13 HTTPS, headers, limits | Pass | `SecurityHeadersMiddleware.cs`, `RequestBodyLimitMiddleware.cs`, request timeouts and HSTS/HTTPS in `UseApi`, forwarded headers from trusted proxies only (`Options/TransportSecurityOptions.cs`), `Options/RequestLimitsOptions.cs` | `SecurityHeadersTests`, `ForwardedHeadersTests`, `ErrorFormatTests` (413 + endpoint override, 504) |
| API-14 RESTful resource design | Pass | `/api/v1/events`, `/api/v1/events/{id}` | `EventsOpenApiTests` |
| API-15 HTTP methods and status codes | Pass | `EventsController.cs` (201 + `Location`, 200, 204), routing 405 + `Allow` | `CreateEventTests`, `DeleteEventTests`, `ErrorFormatTests.Wrong_method_405_with_allow_header` |

### Security

| Item | Status | Implementing files | Covering tests / evidence |
|---|---|---|---|
| SEC-01 Authentication | Pending | `Bearer` scheme defined in OpenAPI, middleware slot in `UseApi` | Feature 002 |
| SEC-02 Authorization | Pending | — | Feature 002 |
| SEC-04 Secrets in deployed environments | Pending | Settings come from the environment; no secret in the image | When a deployed environment exists (by 007) |
| SEC-05 Masking in logs | Pass | `Observability/SensitiveDataMasking.cs`, `Options/LoggingMaskOptions.cs`; no body logging | `LoggingTests` |
| SEC-06 Tenant isolation | Partial | `TenantId`, named filter `Tenant` in `TicketingDbContext.cs`, `TenantStampingInterceptor.cs`, `ConfiguredTenantContext.cs` | `GetEventTests`, `ListEventsTests`, `UpdateEventTests`, `DeleteEventTests` (foreign rows → 404, never counted). Remaining: tenant from a validated token claim, feature 002 |
| SEC-07 Audit trail | Pending | Audit fields on every entity now (`CreatedBy`, `UpdatedBy`, `DeletedBy`) | Append-only audit rows: feature 002 |
| SEC-08 Dependency and secret scanning | Pass | `NuGetAudit*` in `Directory.Build.props`, `security` job in `.github/workflows/ci.yml`, `.github/dependabot.yml` | CI `security` job; negative checks (`NU1903` locally, gitleaks fake secret in CI) |

### Data

| Item | Status | Implementing files | Covering tests / evidence |
|---|---|---|---|
| DAT-01 Persistence base operations | Pass | `Application/Abstractions/IRepository.cs`, `IUnitOfWork.cs`, `Infrastructure/Persistence/Repositories/*` | `EventService*Tests`, Events integration tests |
| DAT-02 Provider-neutral configuration | Pass | `DatabaseProviderExtensions.cs`, `Options/DatabaseOptions.cs`; Npgsql only in Infrastructure | `LayerDependencyTests.Npgsql_is_referenced_only_from_infrastructure`, `StartupValidationTests` (unsupported provider) |
| DAT-03 Migrations | Pass | `Persistence/Migrations/*InitialCreate*`, `DatabaseInitializerHostedService.cs` (dev only), migration bundle in CI | `MigrationTests`, `StartupValidationTests` (Production refuses auto-migrate) |
| DAT-04 Entity base conventions | Pass | `Domain/Common/Entity.cs`, `AuditVersionInterceptor.cs`, `SoftDeleteInterceptor.cs` | `EntityTests`, `EventServiceUpdateTests`, `UpdateEventTests`, `UpdateConcurrencyTests` (changed and unchanged values), `DeleteEventTests`, `DeleteConcurrencyTests`, `EventServiceDeleteTests` (retry after a lost race) |
| DAT-05 Database constraints | Pass | `EventConfiguration.cs` (PK, check constraint, lengths, indexes), `UnitOfWork.cs` (violation → 409) | `MigrationTests` |
| DAT-06 Development seed data | Pass | `Persistence/Seeding/DevDataSeeder.cs` | `DevDataSeederTests` |

### Integration

| Item | Status | Implementing files | Covering tests / evidence |
|---|---|---|---|
| INT-01 Background worker | Pending | — | Feature 005 |
| INT-03 External system integration | Pending | Outbound `HttpClient` defaults carry the correlation ID | Payment sandbox, feature 004 |
| INT-08 Cloud integrations behind interfaces | Pending | Seams described in `docs/architecture.md` | When a cloud adapter is first needed (by 007) |

### Observability

| Item | Status | Implementing files | Covering tests / evidence |
|---|---|---|---|
| OBS-01 Logging service interface | Pass | `ILogger<T>` with source-generated `[LoggerMessage]` methods; Serilog configured once in `Observability/LoggingSetup.cs` | `LoggingTests` |
| OBS-02 Correlation ID in every log | Pass | `Middleware/CorrelationIdMiddleware.cs`, `CorrelationIdDelegatingHandler.cs` | `CorrelationIdTests`, `ErrorFormatTests` |
| OBS-03 Structured JSON logs | Pass | `LoggingSetup.cs` (`Serilog.Expressions` JSON template outside Development, so `@l` is on every line; enrichers, framework noise at Warning) | `LoggingTests`; sample line in `README.md` |
| OBS-04 Health checks | Pass | `/health/live`, `/health/ready` in `UseApi`, DB check in `Infrastructure/DependencyInjection.cs`, `HealthResponseWriters.cs` | `HealthCheckTests`, `ForwardedHeadersTests` (a spoofed `X-Forwarded-For` doesn't unlock details), `DatabaseOutageTests` (503 within 10 s, recovery without restart) |
| OBS-05 Tracing and metrics | Pass | `Observability/OpenTelemetrySetup.cs`, Npgsql tracing in `Infrastructure/DependencyInjection.cs`, `docker-compose.yml` `tracing` profile | `TracingTests` |
| OBS-06 Graceful shutdown and cancellation | Pass | `HostOptions.ShutdownTimeout` = 30 s in `AddApi`, `CA2016` = error in `.editorconfig`, `CancellationToken` on every I/O member | Negative check (`CA2016`) |

### Testing

| Item | Status | Implementing files | Covering tests / evidence |
|---|---|---|---|
| TST-01 Unit tests with mocks | Pass | `tests/Acme.Ticketing.UnitTests` (xUnit v3, NSubstitute, `FakeTimeProvider`) | 65 tests |
| TST-02 Coverage report | Pass | coverlet + ReportGenerator, 80 % gate in `ci.yml` | 89.4 %; CI coverage gate passed; negative check |
| TST-03 Integration tests | Partial | `tests/Acme.Ticketing.IntegrationTests` (Testcontainers, Respawn, `ApiFactory`) | 144 tests. Remaining: authentication cases, feature 002 |
| TST-04 Authorization tests | Pending | — | Feature 002 |
| TST-05 Architecture tests | Pass | `tests/Acme.Ticketing.ArchitectureTests` (ArchUnitNET, `Program.cs` rule) | 7 tests; negative check |

### Delivery and operations

| Item | Status | Implementing files | Covering tests / evidence |
|---|---|---|---|
| DEL-01 Local development environment | Pass | `docker-compose.yml` (PostgreSQL only by default), `.env.example`, `README.md` | `docker compose` config; quickstart walkthrough not yet run by hand (see above) |
| DEL-02 Docker image after a successful build | Pass | `Dockerfile` (chiseled, digest-pinned, non-root), `image` job `needs: [build-test, security]` | CI `image` job (runs only after `build-test` and `security`); local `docker inspect`; container smoke run |
| DEL-05 README and architecture docs | Partial | `README.md`, `docs/architecture.md`, `docs/adr/0001`–`0010` | Remaining: completed in feature 007 |
| OPS-04 Compliance report | Partial | This file | Kept current by every feature |
