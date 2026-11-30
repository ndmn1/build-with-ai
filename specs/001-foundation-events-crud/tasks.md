---

description: "Task list for feature 001: Foundation + Events CRUD"
---

# Tasks: Foundation + Events CRUD

**Input**: Design documents from `specs/001-foundation-events-crud/`

**Prerequisites**: [plan.md](plan.md), [spec.md](spec.md), [research.md](research.md), [data-model.md](data-model.md), [contracts/](contracts/), [quickstart.md](quickstart.md)

**Tests**: Required. The spec (SC-002, SC-003, SC-008, SC-009) and the constitution (principle VII: `TST-01`, `TST-02`, `TST-03`, `TST-05`) require unit, integration and architecture tests that cover every acceptance scenario and at least 80 % of Domain + Application lines. Within each story, write the tests first and confirm they fail before implementing.

**Organization**: Tasks are grouped by user story so each story can be implemented and verified as its own increment. Story phases follow spec priority: US1, US2 (P1); US3, US4, US6 (P2); US5 (P3).

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependency on an incomplete task)
- **[Story]**: The user story the task belongs to (US1–US6 from spec.md)
- Field constraints are cited as `data-model.md` `Entity.Field`; settings constraints as `contracts/configuration.md`; HTTP rules as `contracts/events-api.md` / `contracts/common-http.md`. The cited document is canonical; tasks state only what they add.

## Path Conventions

> **Layout:** the backend lives in `backend/`, beside the frontend's `web/`. Paths in this document such as `src/...`, `tests/...`, `global.json` or `Dockerfile` are relative to `backend/` (constitution v1.1.1, `FE03` note).


Single backend solution at the repository root: `src/Acme.Ticketing.{Domain,Application,Infrastructure,Api}/` and `tests/Acme.Ticketing.{UnitTests,IntegrationTests,ArchitectureTests}/` (plan.md "Project Structure").

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Create the solution, pin the toolchain, and turn on the build-quality settings every later task relies on.

- [X] T001 Create `global.json` pinning SDK `10.0.100` with `rollForward: latestFeature` (research R1, `CB-01`)
- [X] T002 Create `Acme.Ticketing.slnx` and the seven projects (`src/Acme.Ticketing.Domain`, `src/Acme.Ticketing.Application`, `src/Acme.Ticketing.Infrastructure`, `src/Acme.Ticketing.Api` (web), `tests/Acme.Ticketing.UnitTests`, `tests/Acme.Ticketing.IntegrationTests`, `tests/Acme.Ticketing.ArchitectureTests`) with project references Application → Domain; Infrastructure → Application, Domain; Api → Application, Infrastructure; UnitTests → Domain, Application; IntegrationTests → Api; ArchitectureTests → all four src projects (plan.md "Project Structure", `A01`)
- [X] T003 [P] Create `Directory.Build.props`: `net10.0`, `Nullable=enable`, `ImplicitUsings=enable`, `AnalysisLevel=latest-recommended`, `TreatWarningsAsErrors=true`, `EnforceCodeStyleInBuild=true`, `RestorePackagesWithLockFile=true`, `NuGetAudit=true`, `NuGetAuditMode=all`, `NuGetAuditLevel=high`, deterministic informational version (`CB-07`, `CB-08`, research R20)
- [X] T004 [P] Create `Directory.Packages.props` with `ManagePackageVersionsCentrally=true` and pinned versions for every package in plan.md "Technical Context" (Primary Dependencies and Testing) (`CB-08`)
- [X] T005 [P] Create `.editorconfig` with C# formatting/naming rules and `dotnet_diagnostic.CA2016.severity = error` (`CB-06`, `OBS-06`, research R21)
- [X] T006 [P] Create `.gitignore` (bin/obj, `.env`, coverage output, user secrets never in repo), `.dockerignore` (bin/obj, tests, `.git`, `.env`, docs) and `.env.example` with `POSTGRES_USER`, `POSTGRES_PASSWORD` (placeholder), `POSTGRES_DB`, `POSTGRES_PORT` per `contracts/configuration.md` "Docker Compose" (`CB-05`)
- [X] T007 [P] Create `.config/dotnet-tools.json` with local tools `dotnet-ef` (10.x) and `dotnet-reportgenerator-globaltool`
- [X] T008 Add `PackageReference`s (no versions) to each `.csproj` from T002 per layer (Domain: none; Application: FluentValidation abstractions not needed, Riok.Mapperly; Infrastructure: EF Core, Npgsql provider, EFCore.NamingConventions, Npgsql.OpenTelemetry, HealthChecks.EntityFrameworkCore; Api: Asp.Versioning.Mvc(+ApiExplorer), Swashbuckle.AspNetCore, FluentValidation, FluentValidation.DependencyInjectionExtensions, Riok.Mapperly, Serilog.AspNetCore, Serilog.Formatting.Compact, OpenTelemetry packages; tests per research R19), run `dotnet restore` to generate every `packages.lock.json`, and confirm `dotnet build -c Release` reports 0 warnings

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: Layer skeletons, persistence plumbing (tenant + soft-delete filters, audit/version interceptor), the HTTP contract plumbing (envelope, ProblemDetails, central exception handler, validation, strict timestamps, versioning), the composition roots and the shared test harness.

**⚠️ CRITICAL**: No user story work can begin until this phase is complete.

### Domain and Application building blocks

- [X] T009 [P] Create abstract `Entity` in `src/Acme.Ticketing.Domain/Common/Entity.cs`: `Id` assigned with `Guid.CreateVersion7()` in the constructor (data-model.md `Entity.Id`, `Event.Id`), and `Version`, `CreatedAt`, `CreatedBy`, `UpdatedAt`, `UpdatedBy` with non-public setters (data-model.md `Entity.Version`, `Entity.CreatedAt`, `Entity.CreatedBy`, `Entity.UpdatedAt`, `Entity.UpdatedBy`); include a `UtcMicroseconds(DateTimeOffset)` helper that converts to UTC and truncates to whole microseconds (research R5)
- [X] T010 [P] Create `ITenantOwned` (data-model.md `ITenantOwned.TenantId`) and `ISoftDeletable` (data-model.md `ISoftDeletable.IsDeleted`, `ISoftDeletable.DeletedAt`, `ISoftDeletable.DeletedBy`) in `src/Acme.Ticketing.Domain/Common/ITenantOwned.cs` and `src/Acme.Ticketing.Domain/Common/ISoftDeletable.cs`; members are read-only on the public surface so only persistence writes them
- [X] T011 [P] Create `DomainValidationException(string field, string message)` in `src/Acme.Ticketing.Domain/Common/DomainValidationException.cs` (research R4)
- [X] T012 [P] Create Application abstractions in `src/Acme.Ticketing.Application/Abstractions/`: `ITenantContext.cs` (`Guid TenantId`), `ICurrentUser.cs` (`string UserId`), `ICorrelationContext.cs` (`string CorrelationId`), `IRepository.cs` and `IUnitOfWork.cs` with exactly the members in data-model.md "Repository and unit of work", every I/O member taking `CancellationToken` (`DAT-01`, `OBS-06`)
- [X] T013 [P] Create `NotFoundException`, `ConflictException` (carries a client-safe `detail`), `PageRequest` (Page, PageSize) and `PagedResult<T>` (data-model.md "Application-level models"; `TotalPages` = 0 when `TotalCount` = 0 per `contracts/events-api.md` List) in `src/Acme.Ticketing.Application/Common/`
- [X] T014 Create `AddApplication(this IServiceCollection)` in `src/Acme.Ticketing.Application/DependencyInjection.cs`, registering `TimeProvider.System` with `TryAddSingleton` (story tasks add their services here) (`CB-03`)

### Infrastructure persistence and tenancy

- [X] T015 [P] Create `DatabaseOptions` (`Provider` enum with only `PostgreSql`, `ConnectionString` required, `ApplyMigrationsOnStartup`) and its `IValidateOptions` that rejects `ApplyMigrationsOnStartup=true` in Production, plus `TenancyOptions` (`DefaultTenantId` non-empty GUID) in `src/Acme.Ticketing.Infrastructure/Options/` per `contracts/configuration.md` keys `Database:*` and `Tenancy:DefaultTenantId` (`CB-04`, `DAT-03`)
- [X] T016 [P] Create `ConfiguredTenantContext` (returns `TenancyOptions.DefaultTenantId`) and `SystemCurrentUser` (returns `"system"`) in `src/Acme.Ticketing.Infrastructure/Tenancy/` (research R8; data-model.md "Actor")
- [X] T017 Create `TicketingDbContext` in `src/Acme.Ticketing.Infrastructure/Persistence/TicketingDbContext.cs`: applies configurations from the assembly, and for every entity type implementing `ITenantOwned` / `ISoftDeletable` adds the EF Core 10 **named** query filters `Tenant` (`TenantId == ITenantContext.TenantId`) and `SoftDelete` (`!IsDeleted`); configures `Version` as a concurrency token for every `Entity` (research R7, R8; constitution II)
- [X] T018 [P] Create `AuditVersionInterceptor` in `src/Acme.Ticketing.Infrastructure/Persistence/Interceptors/AuditVersionInterceptor.cs`: on insert sets `Version` = 1, `CreatedAt` = `UpdatedAt` = now and `CreatedBy` = `UpdatedBy` = `ICurrentUser.UserId`; on update increments `Version` and sets `UpdatedAt`/`UpdatedBy`; times from `TimeProvider`, UTC, truncated to microseconds (data-model.md `Event.Version`, `Event.CreatedAt`, `Event.CreatedBy`, `Event.UpdatedAt`, `Event.UpdatedBy`; `DAT-04`)
- [X] T019 [P] Create `TenantStampingInterceptor` in `src/Acme.Ticketing.Infrastructure/Persistence/Interceptors/TenantStampingInterceptor.cs`: on insert of `ITenantOwned` sets `TenantId` from `ITenantContext`; on update marks `TenantId` unmodified so it never changes (data-model.md `Event.TenantId`; FR-022)
- [X] T020 [P] Create `SoftDeleteInterceptor` in `src/Acme.Ticketing.Infrastructure/Persistence/Interceptors/SoftDeleteInterceptor.cs`: converts `EntityState.Deleted` of any `ISoftDeletable` into `Modified` with `IsDeleted = true`, `DeletedAt` = now, `DeletedBy` = current user, and lets `AuditVersionInterceptor` increment `Version` (data-model.md `Event.IsDeleted`, `Event.DeletedAt`, `Event.DeletedBy`, `Event.Version`; `D05`). Register it to run before `AuditVersionInterceptor`
- [X] T021 [P] Create `DatabaseProviderExtensions.UseConfiguredProvider(DbContextOptionsBuilder, DatabaseOptions)` in `src/Acme.Ticketing.Infrastructure/Persistence/DatabaseProviderExtensions.cs`: one `switch` calling `UseNpgsql(...)` with migrations assembly = Infrastructure, plus `UseSnakeCaseNamingConvention()` (research R9, `DAT-02`)
- [X] T022 Create `Repository<T>` (generic members from data-model.md, `Remove` marks for deletion, `SetOriginalVersion` sets the `Version` property's original value) and `UnitOfWork` in `src/Acme.Ticketing.Infrastructure/Persistence/Repositories/`; `UnitOfWork.SaveChangesAsync` translates `DbUpdateConcurrencyException` and `DbUpdateException` caused by a PostgreSQL unique/check violation (`PostgresException.SqlState` 23505/23514) into `ConflictException`, so provider-specific code stays in Infrastructure (`DAT-01`, `DAT-02`, `DAT-05`; FR-030)
- [X] T023 Create `DatabaseInitializerHostedService` in `src/Acme.Ticketing.Infrastructure/Persistence/DatabaseInitializerHostedService.cs`: applies pending migrations at startup only when `Database:ApplyMigrationsOnStartup=true` (story US2 adds seeding here) (`DAT-03`)
- [X] T024 Create `AddInfrastructure(this IServiceCollection, IConfiguration)` in `src/Acme.Ticketing.Infrastructure/DependencyInjection.cs`: binds `DatabaseOptions` and `TenancyOptions` with DataAnnotations + custom validators + `ValidateOnStart()`, registers `TicketingDbContext` with the provider switch and the three interceptors, `IRepository<>`, `IUnitOfWork`, `ITenantContext`, `ICurrentUser` (scoped), and the initializer hosted service (`CB-03`, `CB-04`)

### API plumbing (contract: `contracts/common-http.md`)

- [X] T025 [P] Create `CorrelationContext` (scoped `ICorrelationContext` implementation) and `CorrelationIdMiddleware` in `src/Acme.Ticketing.Api/Middleware/`: accept `X-Correlation-ID` only if ≤ 128 chars and `[A-Za-z0-9._:-]`, else generate `Guid.CreateVersion7().ToString("N")`; push `CorrelationId` into Serilog `LogContext`, tag `Activity.Current`, write the response header via `OnStarting` (`OBS-02`; research R12)
- [X] T026 [P] Create `Envelope<T>` (`data`, `meta`) and `EnvelopeResultFilter` in `src/Acme.Ticketing.Api/Infrastructure/`: wraps every 2xx `ObjectResult` that is not already an envelope or ProblemDetails; `PagedResult<T>` → `data = items`, `meta = { page, pageSize, totalCount, totalPages }`; single resources → `meta = {}`; 204 and non-object results untouched (`API-05`; research R10)
- [X] T027 [P] Create `ProblemDetailsSetup` in `src/Acme.Ticketing.Api/Infrastructure/ProblemDetailsSetup.cs`: `AddProblemDetails` with `CustomizeProblemDetails` adding `traceId` (W3C id of `Activity.Current`) and `correlationId` to every ProblemDetails, including `[ApiController]` client errors and status-code-pages responses (`API-06`)
- [X] T028 [P] Create `GlobalExceptionHandler : IExceptionHandler` in `src/Acme.Ticketing.Api/Infrastructure/GlobalExceptionHandler.cs`: `DomainValidationException` and `FluentValidation.ValidationException` → 400 with camelCase `errors`; `NotFoundException` → 404; `ConflictException` → 409 with its detail; `BadHttpRequestException` → its status (413, 400); anything else → 500 `"An unexpected error occurred"`; outside Development no exception message, stack trace or SQL in the body; logs once at Warning (4xx) or Error (5xx) with correlation ID and sets the `ErrorLogged` marker in `HttpContext.Items` so `ErrorResponseLoggingMiddleware` (T092) doesn't log it again (`API-07`; research R10)
- [X] T029 [P] Create `ValidationActionFilter` in `src/Acme.Ticketing.Api/Infrastructure/ValidationActionFilter.cs`: for every action argument resolve `IValidator<T>`, validate, and short-circuit with a 400 ValidationProblemDetails whose `errors` keys are camelCase (`API-04`; research R4). An argument whose type name ends in `Request` with no registered validator throws `InvalidOperationException`, so a missing registration fails tests instead of silently skipping validation
- [X] T030 [P] Create `StrictUtcDateTimeOffsetConverter` (JSON: requires `Z` or explicit offset, else `JsonException` naming the field; always writes UTC with `Z`) and `StrictDateTimeOffsetModelBinder` + provider (query string, same rules) in `src/Acme.Ticketing.Api/Infrastructure/` (research R5; clarification Q2)
- [X] T031 [P] Create `AllowedQueryParametersAttribute` (action filter) in `src/Acme.Ticketing.Api/Infrastructure/AllowedQueryParametersAttribute.cs`: any query parameter name not in the list → 400 ProblemDetails naming the parameter (research R17; FR-026)
- [X] T032 [P] Create `LoggingSetup` in `src/Acme.Ticketing.Api/Observability/LoggingSetup.cs`: configure Serilog once (`builder.Host.UseSerilog`, console sink, read `Serilog:*` overrides, `UseSerilogRequestLogging` at Information) (`OBS-01`; US6 extends it)
- [X] T033 Create `AddApi(this WebApplicationBuilder)` and `UseApi(this WebApplication)` in `src/Acme.Ticketing.Api/DependencyInjection.cs`: controllers with global `ValidationActionFilter` and `EnvelopeResultFilter`; `AddValidatorsFromAssembly(typeof(DependencyInjection).Assembly)` (FluentValidation.DependencyInjectionExtensions) so every validator added by story tasks is registered; `ApiBehaviorOptions.InvalidModelStateResponseFactory` producing the model-binding 400 (malformed/empty JSON, time without offset) per `contracts/common-http.md` "Model-binding errors": keys `$.startsAt` → `startsAt` (strip `$.`, camelCase each segment), argument-level keys (`""` or the argument name, e.g. `request`) → `body`, argument-level "field is required" messages dropped when field errors exist, built with `ProblemDetailsFactory.CreateValidationProblemDetails` so T027 adds `traceId`/`correlationId`; JSON camelCase + strict converter, strict model binder provider, `Asp.Versioning.Mvc` + ApiExplorer (URL segment `api/v{version:apiVersion}`, default 1.0, `ReportApiVersions`), ProblemDetails + `GlobalExceptionHandler` with `SuppressDiagnosticsCallback` for handled exceptions, status code pages producing ProblemDetails, `HostOptions.ShutdownTimeout` = 30 s, scoped `ICorrelationContext`; `UseApi` wires the pipeline in the order in plan.md "Key design notes → Request flow" (`CB-03`, `API-02`, `OBS-06`)
- [X] T034 Create `src/Acme.Ticketing.Api/Program.cs` that only calls `AddApplication()`, `AddInfrastructure(builder.Configuration)`, `AddApi()`, `Build()`, `UseApi()`, `Run()`, and declares `public partial class Program;` for tests (`CB-03`)
- [X] T035 [P] Create `src/Acme.Ticketing.Api/appsettings.json` (`Tenancy:DefaultTenantId` GUID, defaults from `contracts/configuration.md`, no connection string or secret) and `src/Acme.Ticketing.Api/appsettings.Development.json` (`Database:ApplyMigrationsOnStartup=true`); add `UserSecretsId` to `src/Acme.Ticketing.Api/Acme.Ticketing.Api.csproj` and `src/Acme.Ticketing.Api/Properties/launchSettings.json` with http port 5080 (`CB-05`; quickstart.md §1)

### Shared test harness and architecture rules

- [X] T036 [P] Create `LayerDependencyTests` in `tests/Acme.Ticketing.ArchitectureTests/LayerDependencyTests.cs` with ArchUnitNET: Domain depends on no `Microsoft.EntityFrameworkCore*`, `Microsoft.AspNetCore*`, `Npgsql*` or other layer; Application depends only on Domain (no Infrastructure, Api, EF Core, ASP.NET Core); Infrastructure does not depend on Api; `Npgsql*` is referenced only from Infrastructure; Api types other than `Program` do not depend on Infrastructure (`TST-05`, `A01`; FR-001, SC-008)
- [X] T037 [P] Create `CompositionRootTests` in `tests/Acme.Ticketing.ArchitectureTests/CompositionRootTests.cs`: reads `src/Acme.Ticketing.Api/Program.cs` source and asserts that its statements are only the layer `Add*`/`Use*` calls, `Build`, `Run` and the partial class declaration (`CB-03`; FR-002)
- [X] T038 [P] Create `EntityTests` in `tests/Acme.Ticketing.UnitTests/Domain/Common/EntityTests.cs`: new entities get distinct version-7 GUIDs in creation order; `UtcMicroseconds` converts offsets to UTC and truncates ticks below 1 µs (data-model.md `Entity.Id`; research R5)
- [X] T039 Create the integration harness in `tests/Acme.Ticketing.IntegrationTests/Infrastructure/`: `PostgresFixture.cs` (one `Testcontainers.PostgreSql` 18 container per run, xUnit v3 assembly fixture), `ApiFactory.cs` (`WebApplicationFactory<Program>`, environment `Testing`, connection string from the container, `MigrateAsync` on start, Respawn reset excluding `__EFMigrationsHistory`, hooks to override settings/environment), `InMemoryLogSink.cs` (captures Serilog events per test), and `TestOnlyController.cs` added as an application part with `throw` (500), `slow` (exceeds timeout), `echo` (accepts a body), `echo-large` (accepts a body, `[RequestSizeLimit(2_097_152)]`) and `db` (runs `SELECT 1` through `TicketingDbContext`, honouring the `CancellationToken`) endpoints. Add `tests/Acme.Ticketing.IntegrationTests/AssemblyInfo.cs` with `[assembly: CollectionBehavior(DisableTestParallelization = true)]`: the shared container and the Respawn reset are not safe for parallel test classes (one class's reset or inserts would break another's counts and race assertions) (`T03`; research R19)

**Checkpoint**: `dotnet build` is clean, architecture tests pass, and the API starts (with no endpoints yet) against the test container.

---

## Phase 3: User Story 1 - Run the service locally and confirm it is healthy (Priority: P1) 🎯 MVP

**Goal**: A developer goes from a fresh clone to a running, ready service with one dependency command; health, fail-fast settings, API docs page and the CI pipeline with container image are in place.

**Independent Test**: Follow README (quickstart.md §1–§3): `docker compose up -d` starts only PostgreSQL, `/health/live` and `/health/ready` return 200, stopping the database flips readiness to 503 while liveness stays 200, a missing connection string stops startup naming the key, `/swagger` shows v1; CI runs green and produces the image only after build, tests and scans.

### Tests for User Story 1 ⚠️ write first, confirm they fail

- [X] T040 [P] [US1] Create `HealthCheckTests` in `tests/Acme.Ticketing.IntegrationTests/Health/HealthCheckTests.cs`: live → 200 `Healthy`; ready → 200 with DB up; detailed JSON body only for a caller IP inside `HealthChecks:InternalNetworks`, plain text otherwise; no envelope (US1-2; `OBS-04`). The outage case (US1-3, SC-007) MUST NOT stop the shared `PostgresFixture` container: it starts its **own** PostgreSQL container bound to a fixed host port (a free port chosen at test start, `WithPortBinding(hostPort, 5432)`) so the connection string stays valid across stop/start, and its own `ApiFactory` pointing at it. After stopping that container ready → 503 within 10 s while live → 200, and a database-touching request (the test-only `db` endpoint) → 500 ProblemDetails with title "An unexpected error occurred", `traceId`, `correlationId`, and no Npgsql, SQL or connection details in the body. After starting the container again, ready → 200 and the `db` request → 200 within 10 s, without restarting the app (spec edge case "database becomes unavailable"; `contracts/common-http.md` 500 row)
- [X] T041 [P] [US1] Create `StartupValidationTests` in `tests/Acme.Ticketing.IntegrationTests/Configuration/StartupValidationTests.cs`: host start fails with `OptionsValidationException` naming `Database:ConnectionString` when missing, `Tenancy:DefaultTenantId` when empty, `Database:Provider` when unsupported, and `Database:ApplyMigrationsOnStartup` when `true` in Production (US1-4; `CB-04`; `contracts/configuration.md`)
- [X] T042 [P] [US1] Create `ApiDocsTests` in `tests/Acme.Ticketing.IntegrationTests/OpenApi/ApiDocsTests.cs`: in Development `/swagger/v1/swagger.json` and `/swagger` return 200; in Production they return 404 unless `ApiDocs:Enabled=true`; the document defines a `Bearer` security scheme applied to no operation; every ApiExplorer description in group `v1` appears in the document with 400/404/405/409/413/415/500 ProblemDetails responses (US1-5; `API-03`; FR-018)

### Implementation for User Story 1

- [X] T043 [P] [US1] Register the database health check in `src/Acme.Ticketing.Infrastructure/DependencyInjection.cs`: `AddHealthChecks().AddDbContextCheck<TicketingDbContext>(tags: ["ready"], timeout: 5 s)` (research R13)
- [X] T044 [P] [US1] Create `HealthCheckOptions` (`InternalNetworks` CIDR list, default loopback, validated) in `src/Acme.Ticketing.Api/Options/HealthCheckOptions.cs` and `HealthResponseWriters` (plain status text vs detailed JSON with per-check status, duration, error) in `src/Acme.Ticketing.Api/Observability/HealthResponseWriters.cs` per `contracts/common-http.md` "Health" (`HealthChecks:InternalNetworks` in `contracts/configuration.md`)
- [X] T045 [US1] Map `/health/live` (no checks) and `/health/ready` (tag `ready`) outside `/api/v1` and exempt from the envelope in `src/Acme.Ticketing.Api/DependencyInjection.cs`, binding `HealthCheckOptions` with `ValidateOnStart()` (depends on T043, T044)
- [X] T046 [P] [US1] Create `ApiDocsOptions` in `src/Acme.Ticketing.Api/Options/ApiDocsOptions.cs`, `SwaggerSetup` in `src/Acme.Ticketing.Api/OpenApi/SwaggerSetup.cs` (one document per ApiExplorer version group, UI at `/swagger` with version drop-down, `Bearer` scheme defined but not applied, only `*Request`/`*Response`/`Envelope`/`ProblemDetails` schemas) and `ProblemDetailsOperationFilter` in `src/Acme.Ticketing.Api/OpenApi/ProblemDetailsOperationFilter.cs` (research R11; `API-03`)
- [X] T047 [US1] Register Swagger in `AddApi` and map document + UI in `UseApi` only when the environment is Development or `ApiDocs:Enabled=true`, in `src/Acme.Ticketing.Api/DependencyInjection.cs` (depends on T046)
- [X] T048 [P] [US1] Create `docker-compose.yml`: `postgres` (PostgreSQL 18, credentials and port from `.env`, named volume, `pg_isready` healthcheck) as the only default service, and `aspire-dashboard` (OTLP 4317, UI 18888) under profile `tracing` (`DEL-01`; research R14)
- [X] T049 [P] [US1] Create the multi-stage `Dockerfile`: SDK 10 build stage with `dotnet restore --locked-mode` and `publish -c Release`, runtime `mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled` pinned by digest, runs as the non-root `app` user, no secrets, `ASPNETCORE_HTTP_PORTS=8080` (`DEL-02`; research R20)
- [X] T050 [P] [US1] Create `.github/workflows/ci.yml` (push + pull_request) with jobs `build-test` (setup .NET from `global.json`, `dotnet tool restore`, `dotnet restore --locked-mode`, `dotnet format --verify-no-changes`, `dotnet build -c Release`, `dotnet test -c Release --filter "Category!=Performance" --collect:"XPlat Code Coverage"` (the SC-005 performance test targets a developer machine and runs locally in T110, not on shared runners), ReportGenerator HTML + `JsonSummary` filtered to Domain + Application, fail below 80 % line coverage, upload coverage artifact, `dotnet ef migrations has-pending-model-changes`, build and upload an `efbundle`), `security` (`dotnet list package --vulnerable --include-transitive --format json` failing on High/Critical; gitleaks CLI container over full history with `fetch-depth: 0`), and `image` (`needs: [build-test, security]`, `docker build -t acme-ticketing-api:${{ github.sha }}`, fail if `docker inspect` reports root/empty user) (`CB-06`, `SEC-08`, `TST-02`, `DEL-02`; FR-051, FR-052)
- [X] T051 [P] [US1] Create `.github/dependabot.yml` with weekly updates for `nuget`, `github-actions` and `docker` (`SEC-08`)
- [X] T052 [US1] Create `README.md`: prerequisites (.NET 10 SDK, Docker, Git), `git config core.hooksPath .githooks`, `.env` + user-secrets setup with `Timeout=5` in the connection string, `docker compose up -d`, run, test (including the separate `--filter "Category=Performance"` run) and coverage commands, configuration table from `contracts/configuration.md`, project structure, dependency direction and naming conventions (`CB-01`, `CB-02`, `CB-05`, `DEL-05`; SC-001)

**Checkpoint**: US1 is independently verifiable: health, fail-fast settings, docs page, compose, CI and image all work with zero business endpoints.

---

## Phase 4: User Story 2 - Create an event and view it (Priority: P1)

**Goal**: Organizers create an event and fetch it by ID; the event is tenant-stamped, audited and returned in the envelope with UTC times.

**Independent Test**: `POST /api/v1/events` with a future `+07:00` start → 201 with `Location` and `data.startsAt` in `Z`; `GET` that location → 200 with the same fields, `version: 1`, `createdBy: "system"`; invalid title / end before start / no offset → 400 naming each field; unknown or malformed ID → 404 ProblemDetails (quickstart.md §4 first four rows).

### Tests for User Story 2 ⚠️ write first, confirm they fail

- [X] T053 [P] [US2] Create `EventCreateTests` in `tests/Acme.Ticketing.UnitTests/Domain/Events/EventCreateTests.cs` covering `Event.Create` rules for data-model.md `Event.Title`, `Event.Description`, `Event.StartsAt`, `Event.EndsAt` (trim, whitespace-only, 200/201 chars, 4 000/4 001 chars, empty description → null, offset → UTC + microsecond truncation, end equal to start rejected, start before `now` rejected), asserting `DomainValidationException.Field`
- [X] T054 [P] [US2] Create `EventServiceCreateGetTests` in `tests/Acme.Ticketing.UnitTests/Application/Events/EventServiceCreateGetTests.cs` with NSubstitute `IEventRepository`/`IUnitOfWork` and `FakeTimeProvider`: create adds the entity, saves once with the token and returns an `EventResponse`; get returns the mapped response; get of a missing ID throws `NotFoundException`
- [X] T055 [P] [US2] Create `CreateEventTests` in `tests/Acme.Ticketing.IntegrationTests/Events/CreateEventTests.cs`: 201 + `Location: /api/v1/events/{id}` + envelope with `meta: {}`; `+07:00` input returned as same moment in `Z`; client-supplied `id`, `version`, `createdBy`, `tenantId` ignored; stored `tenant_id` equals `Tenancy:DefaultTenantId`; 400 with `errors.title` and `errors.endsAt` for blank title and end before start; 400 `errors.startsAt` for a time without offset; 400 `errors.title` for a 201-character title, 400 `errors.description` for a 4 001-character description, 400 `errors.startsAt` for a start in the past; 201 for a 200-character title with surrounding spaces (stored trimmed); 400 `errors.body` for malformed and empty JSON; no 400 response anywhere has a `$.`-prefixed or `request` key, and all carry `traceId` and `correlationId` (US2-1, US2-3; `contracts/events-api.md` Create; `contracts/common-http.md` "Model-binding errors")
- [X] T056 [P] [US2] Create `GetEventTests` in `tests/Acme.Ticketing.IntegrationTests/Events/GetEventTests.cs`: 200 with all `EventResponse` fields, `version: 1`, `createdBy`/`updatedBy` `"system"`, `createdAt == updatedAt`, no `tenantId` or deletion fields in the JSON; 404 ProblemDetails for an unknown ID, a malformed ID, and an event row inserted directly with another `tenant_id` (US2-2, US2-4; FR-023, FR-029)
- [X] T057 [P] [US2] Create `MigrationTests` in `tests/Acme.Ticketing.IntegrationTests/Persistence/MigrationTests.cs`: migrations apply to an empty database; the `events` table has the column types, nullability, `pk_events`, `ck_events_ends_after_starts` and both indexes from data-model.md "Constraints and indexes"; a direct insert violating the check constraint surfaces as `ConflictException` from `IUnitOfWork` (`DAT-03`, `DAT-05`)
- [X] T058 [P] [US2] Create `DevDataSeederTests` in `tests/Acme.Ticketing.IntegrationTests/Persistence/DevDataSeederTests.cs`: running the seeder twice in `Testing` leaves the same rows (deterministic IDs, no duplicates); the seeder does nothing in Production (`DAT-06`; FR-017)

### Implementation for User Story 2

- [X] T059 [US2] Create `Event : Entity, ITenantOwned, ISoftDeletable` in `src/Acme.Ticketing.Domain/Events/Event.cs` with private constructor and `static Event Create(string title, string? description, DateTimeOffset startsAt, DateTimeOffset endsAt, DateTimeOffset now)` enforcing data-model.md `Event.Title`, `Event.Description`, `Event.StartsAt`, `Event.EndsAt` via `DomainValidationException(field, message)` with camelCase field names (data-model.md "Domain behaviour → Create")
- [X] T060 [P] [US2] Create `EventConfiguration` in `src/Acme.Ticketing.Infrastructure/Persistence/Configurations/EventConfiguration.cs`: table `events`, columns, types, lengths and nullability for data-model.md `Event.Id`, `Event.TenantId`, `Event.Title`, `Event.Description`, `Event.StartsAt`, `Event.EndsAt`, `Event.Version`, `Event.CreatedAt`, `Event.CreatedBy`, `Event.UpdatedAt`, `Event.UpdatedBy`, `Event.IsDeleted`, `Event.DeletedAt`, `Event.DeletedBy`; `Id` not database-generated; check constraint `ck_events_ends_after_starts`; indexes `ix_events_tenant_id_starts_at_id` and `ix_events_tenant_id_created_at_id`; no unique index on title (data-model.md "Constraints and indexes")
- [X] T061 [P] [US2] Create `IEventRepository : IRepository<Event>` in `src/Acme.Ticketing.Application/Events/IEventRepository.cs` and `EventRepository` in `src/Acme.Ticketing.Infrastructure/Persistence/Repositories/EventRepository.cs` (US3 adds `SearchAsync`); register in `src/Acme.Ticketing.Infrastructure/DependencyInjection.cs`
- [X] T062 [P] [US2] Create `CreateEventCommand` and `EventResponse` records (data-model.md "Application-level models") and Mapperly `EventMapper` (`Event` → `EventResponse` only) in `src/Acme.Ticketing.Application/Events/` (`A03`, `API-08`)
- [X] T063 [US2] Create `IEventService` and `EventService` with `CreateAsync` (calls `Event.Create` with `TimeProvider.GetUtcNow()`, `Add`, `SaveChangesAsync`, map) and `GetAsync` (`NotFoundException` when absent) in `src/Acme.Ticketing.Application/Events/`; register in `src/Acme.Ticketing.Application/DependencyInjection.cs` (depends on T059, T061, T062)
- [X] T064 [US2] Add the initial migration `InitialCreate` under `src/Acme.Ticketing.Infrastructure/Persistence/Migrations/` with `dotnet ef migrations add InitialCreate --project src/Acme.Ticketing.Infrastructure --startup-project src/Acme.Ticketing.Api`; confirm `has-pending-model-changes` reports none (depends on T060)
- [X] T065 [P] [US2] Create `CreateEventRequest` and `CreateEventRequestValidator` in `src/Acme.Ticketing.Api/Contracts/Events/` enforcing the `contracts/events-api.md` Create field rules (same limits as data-model.md `Event.Title`, `Event.Description`, `Event.StartsAt`, `Event.EndsAt`; start-not-in-past checked against injected `TimeProvider`)
- [X] T066 [P] [US2] Create Mapperly `EventsApiMapper` in `src/Acme.Ticketing.Api/Mapping/EventsApiMapper.cs` with `CreateEventRequest` → `CreateEventCommand` (`API-08`)
- [X] T067 [US2] Create `EventsController` in `src/Acme.Ticketing.Api/Controllers/V1/EventsController.cs`: `[ApiController]`, `[ApiVersion("1.0")]`, route `api/v{version:apiVersion}/events`; `POST` with `[Consumes("application/json")]` → `CreatedAtAction` (201 + `Location`); `GET {id:guid}` → 200; `[ProducesResponseType<Envelope<EventResponse>>]` and ProblemDetails response types; every action takes and forwards `CancellationToken` (depends on T063, T065, T066)
- [X] T068 [US2] Create `DevDataSeeder` in `src/Acme.Ticketing.Infrastructure/Persistence/Seeding/DevDataSeeder.cs` (about 10 future events with fixed GUIDs for the default tenant, insert only missing IDs) and call it from `DatabaseInitializerHostedService` only in `Development` or `Testing` (data-model.md "Development seed data"; `DAT-06`)

**Checkpoint**: US1 + US2 deliver the MVP: a healthy service that creates and returns tenant-scoped events through every layer.

---

## Phase 5: User Story 3 - Browse events as a paged list (Priority: P2)

**Goal**: Paged, filtered and allow-list-sorted event list with stable ordering and paging info in `meta`.

**Independent Test**: Seed 25 events; default request → 20 items, `meta` page 1 / size 20 / total 25 / pages 2; page 2 → 5 distinct items; filter + sort returns the right ordered subset with ID tie-break; `pageSize=500`, `sort=password`, `foo=1` → 400 naming the parameter; no match → `data: []`, `totalCount: 0`, `totalPages: 0`.

### Tests for User Story 3 ⚠️ write first, confirm they fail

- [X] T069 [P] [US3] Create `EventServiceListTests` in `tests/Acme.Ticketing.UnitTests/Application/Events/EventServiceListTests.cs`: `ListAsync` passes the query to `SearchAsync`, maps items, and computes `TotalPages` (including 0 for no results and a page beyond the last)
- [X] T070 [P] [US3] Create `ListEventsTests` in `tests/Acme.Ticketing.IntegrationTests/Events/ListEventsTests.cs` covering US3-1 to US3-5 and the edge cases: defaults 20/page, page 2 without repeats, page beyond last → empty with correct `meta`, case-insensitive title contains, inclusive `startsFrom`/`startsTo`, each sort (`title`, `startsAt`, `createdAt`, with `-`), identical sort keys ordered by `id` ascending and stable across repeats, 400 for `page=0`, `pageSize=0`, `pageSize=101`, `sort=password`, unknown parameter, `startsFrom > startsTo`, `startsFrom` without offset; deleted rows (inserted directly with `is_deleted = true`) and other-tenant rows are neither listed nor counted (`contracts/events-api.md` List; FR-025, FR-026)
- [X] T071 [P] [US3] Create `EventsPerformanceTests` (trait `Category=Performance`) in `tests/Acme.Ticketing.IntegrationTests/Performance/EventsPerformanceTests.cs`: bulk-insert 10 000 events for the default tenant, then measure 200 list requests (mixed sorts/filters) and 200 get-by-ID requests; assert p95 < 1 s for each (SC-005). CI excludes this category (T050); it runs locally with `dotnet test --filter "Category=Performance"` (T110), and the README documents that command (T052)

### Implementation for User Story 3

- [X] T072 [P] [US3] Create `ListEventsQuery` and `EventSortField` (`Title`, `StartsAt`, `CreatedAt`) in `src/Acme.Ticketing.Application/Events/ListEventsQuery.cs` (data-model.md `ListEventsQuery`) and add `SearchAsync(ListEventsQuery, CancellationToken)` returning `(IReadOnlyList<Event> Items, int TotalCount)` to `src/Acme.Ticketing.Application/Events/IEventRepository.cs`
- [X] T073 [US3] Implement `SearchAsync` in `src/Acme.Ticketing.Infrastructure/Persistence/Repositories/EventRepository.cs`: trimmed title `ToLower().Contains`, inclusive start range, allow-listed sort with `ThenBy(Id)` tie-break, count query + `Skip/Take` page query, `AsNoTracking` (research R17) (depends on T072)
- [X] T074 [US3] Add `ListAsync(ListEventsQuery, CancellationToken)` returning `PagedResult<EventResponse>` to `IEventService`/`EventService` in `src/Acme.Ticketing.Application/Events/` (depends on T072)
- [X] T075 [P] [US3] Create `ListEventsRequest` (`page` = 1, `pageSize` = 20, `title`, `startsFrom`, `startsTo`, `sort` = `startsAt`) and `ListEventsRequestValidator` in `src/Acme.Ticketing.Api/Contracts/Events/` enforcing the `contracts/events-api.md` List parameter rules; add `ListEventsRequest` → `ListEventsQuery` (parsing `-` prefix into `SortDescending`) to `src/Acme.Ticketing.Api/Mapping/EventsApiMapper.cs`
- [X] T076 [US3] Add `GET` list action to `src/Acme.Ticketing.Api/Controllers/V1/EventsController.cs` with `[FromQuery] ListEventsRequest`, `[AllowedQueryParameters("page","pageSize","title","startsFrom","startsTo","sort")]`, returning `PagedResult<EventResponse>` so the envelope filter fills `meta`; document `Envelope<IReadOnlyList<EventResponse>>` (depends on T074, T075)

**Checkpoint**: US3 works on top of US2 and is verified by `ListEventsTests` and the performance test.

---

## Phase 6: User Story 4 - Update an event without overwriting someone else's change (Priority: P2)

**Goal**: Full-replace update guarded by the body `version`; stale, resent or racing updates get 409 and change nothing.

**Independent Test**: Create an event, `PUT` with `version: 1` → 200 with `version: 2` and new `updatedAt`; repeat the same `PUT` → 409 with the contract detail and no change; two simultaneous `PUT`s with the same version → exactly one 200 and one 409.

### Tests for User Story 4 ⚠️ write first, confirm they fail

- [X] T077 [P] [US4] Create `EventUpdateTests` in `tests/Acme.Ticketing.UnitTests/Domain/Events/EventUpdateTests.cs`: same rules as create for data-model.md `Event.Title`, `Event.Description`, `Event.EndsAt`; for data-model.md `Event.StartsAt`, keeping the stored past start is allowed but moving to a different past time is rejected (data-model.md "Domain behaviour → Update")
- [X] T078 [P] [US4] Create `EventServiceUpdateTests` in `tests/Acme.Ticketing.UnitTests/Application/Events/EventServiceUpdateTests.cs`: missing event → `NotFoundException`; command version ≠ entity version → `ConflictException` with the contract detail and no save; matching version → `Update`, `SetOriginalVersion(entity, command.Version)`, one save, mapped response
- [X] T079 [P] [US4] Create `UpdateEventTests` in `tests/Acme.Ticketing.IntegrationTests/Events/UpdateEventTests.cs`: 200 with incremented `version`, changed `updatedAt`/`updatedBy`, unchanged `createdAt`/`createdBy` (US4-1); stale version → 409 with detail "The event was changed by someone else. Fetch it again and retry." and the row unchanged (US4-2); identical resent PUT → 409 (clarification Q1); missing `version` → 400 `errors.version`; end before start → 400 (US4-4); 201-character title → 400 `errors.title`; 4 001-character description → 400 `errors.description`; moving the start to a different past time → 400 `errors.startsAt`; unknown, malformed, soft-deleted (set directly in DB) and other-tenant IDs → 404 (US4-5) (`contracts/events-api.md` Update)
- [X] T080 [P] [US4] Create `UpdateConcurrencyTests` in `tests/Acme.Ticketing.IntegrationTests/Events/UpdateConcurrencyTests.cs`: 50 iterations of two parallel PUTs with the same version on a fresh event; assert exactly one 200 and one 409 every time and final `version` = 2 (US4-3, SC-003; `DAT-04`)

### Implementation for User Story 4

- [X] T081 [US4] Add `void Update(string title, string? description, DateTimeOffset startsAt, DateTimeOffset endsAt, DateTimeOffset now)` to `src/Acme.Ticketing.Domain/Events/Event.cs`, enforcing data-model.md `Event.Title`, `Event.Description`, `Event.EndsAt`, and for `Event.StartsAt` the narrower update rule: `startsAt` equal to the current stored value is allowed even if past, otherwise `startsAt >= now`
- [X] T082 [US4] Create `UpdateEventCommand` (data-model.md `UpdateEventCommand`) and add `UpdateAsync` to `IEventService`/`EventService` in `src/Acme.Ticketing.Application/Events/`: load → compare `Version` (mismatch → `ConflictException` with the contract detail) → `event.Update(...)` → `SetOriginalVersion` → `SaveChangesAsync` → map (research R7) (depends on T081)
- [X] T083 [P] [US4] Create `UpdateEventRequest` (with `long? Version` so absence is detectable) and `UpdateEventRequestValidator` (create rules plus `version` required) in `src/Acme.Ticketing.Api/Contracts/Events/`; add `(Guid id, UpdateEventRequest)` → `UpdateEventCommand` to `src/Acme.Ticketing.Api/Mapping/EventsApiMapper.cs`. The validator does not check start-in-past (the domain owns the "keep current start" rule)
- [X] T084 [US4] Add `PUT {id:guid}` with `[Consumes("application/json")]` → 200 to `src/Acme.Ticketing.Api/Controllers/V1/EventsController.cs`, with 409 in the documented responses (depends on T082, T083)

**Checkpoint**: US4 is verified independently by its unit, integration and concurrency tests.

---

## Phase 7: User Story 6 - Trace a request and get consistent errors (Priority: P2)

**Goal**: Correlation IDs everywhere, every error in one ProblemDetails format logged exactly once, structured masked JSON logs outside Development, trace export, security headers and request limits.

**Independent Test**: Run quickstart.md §5 and §6: correlation header echoed or generated and present on every log event; unknown route / wrong method / wrong media type / too large / conflict / not found / unexpected failure / timeout all return ProblemDetails with `traceId` and `correlationId` and one log entry; Staging logs are JSON with the required fields and masked values; one trace shows the HTTP span and its DB child span; `nosniff` and `no-store` on every `/api` response.

### Tests for User Story 6 ⚠️ write first, confirm they fail

- [X] T085 [P] [US6] Create `CorrelationIdTests` in `tests/Acme.Ticketing.IntegrationTests/Observability/CorrelationIdTests.cs`: a valid `X-Correlation-ID` is echoed; absent → a generated value is returned; over 128 chars or with disallowed characters → replaced; every captured log event for the request carries the same `CorrelationId` (SC-006); a named `HttpClient` created from the app's factory forwards the header to a stub handler (US6-1, US6-2; FR-008)
- [X] T086 [P] [US6] Create `ErrorFormatTests` in `tests/Acme.Ticketing.IntegrationTests/Observability/ErrorFormatTests.cs`: for 400 (validation and malformed JSON), 404 (unknown route `/api/v1/nope` and unknown event), 405 (`PATCH /api/v1/events`, with `Allow` header), 409 (stale update), 413 (`echo` with a body over 1 MB and its `Content-Length` set; the `echo-large` endpoint with `[RequestSizeLimit(2_097_152)]` accepts a 1.5 MB body, proving the per-endpoint override), 415 (`text/plain` POST), 500 (`throw`) and 504 (`slow` with a 1 s timeout override): `application/problem+json`, `status`, `title`, `traceId`, `correlationId`, and exactly one captured log event at Warning (4xx) or Error (5xx) for that correlation ID; in Production the 500 body has no exception message, stack trace or SQL (US6-3, US6-4; SC-002; `API-06`, `API-07`)
- [X] T087 [P] [US6] Create `LoggingTests` in `tests/Acme.Ticketing.IntegrationTests/Observability/LoggingTests.cs`: in `Staging` the console output is compact JSON with `@t`, `@l`, `@m`, `CorrelationId`, `TraceId`, `Environment`, `Version`, `UserId`; properties named per `Logging:Masking:PropertyNames` (e.g. `Password`, `Token`, `Email`) are rendered `***` including inside destructured objects; no request or response body is logged; `Microsoft.*` Information events are suppressed (US6-5; `OBS-01`, `OBS-03`, `SEC-05`)
- [X] T088 [P] [US6] Create `SecurityHeadersTests` in `tests/Acme.Ticketing.IntegrationTests/Observability/SecurityHeadersTests.cs`: `X-Content-Type-Options: nosniff` on every response (including errors and health), `Cache-Control` equal to `no-store` on every `/api/*` response, including the 404 (unknown event), 409, 413 and 500 responses produced by the exception handler (the test keeps the exact match because the `OnStarting` overwrite is what's being verified), `api-supported-versions: 1.0` on versioned endpoints. Redirect and HSTS cases run in `Staging` with `HttpsRedirection:HttpsPort=443` and a non-localhost host (the client base address is `http://api.test` / `https://api.test`, because HSTS skips `localhost`): `http://api.test/api/v1/events` → 307 to `https://api.test/api/v1/events`, and `https://api.test/...` responses carry `Strict-Transport-Security`. In `Development` with the same host there is neither (US6-7; `API-13`)
- [X] T089 [P] [US6] Create `TracingTests` in `tests/Acme.Ticketing.IntegrationTests/Observability/TracingTests.cs`: with the OpenTelemetry in-memory exporter registered, `GET /api/v1/events/{id}` yields one trace containing the ASP.NET Core server span and a child Npgsql span; with `OpenTelemetry:OtlpEndpoint` unset no OTLP exporter is registered (US6-6; `OBS-05`; FR-050)

### Implementation for User Story 6

- [X] T090 [P] [US6] Create `LoggingMaskOptions` in `src/Acme.Ticketing.Api/Options/LoggingMaskOptions.cs` and `SensitiveDataDestructuringPolicy` + `SensitivePropertyMaskingEnricher` in `src/Acme.Ticketing.Api/Observability/` (case-insensitive name match, value → `***`) per `Logging:Masking:PropertyNames` in `contracts/configuration.md` (`SEC-05`; research R12)
- [X] T091 [US6] Extend `src/Acme.Ticketing.Api/Observability/LoggingSetup.cs`: `RenderedCompactJsonFormatter` outside Development and readable text in Development; enrichers `Environment`, `Version` (assembly informational version), `UserId` (from `ICurrentUser`), trace/span IDs; masking policy and enricher; `Microsoft.*`/`System.*` at Warning with `Microsoft.Hosting.Lifetime` at Information; no body or header logging (`OBS-03`) (depends on T090)
- [X] T092 [US6] Create `ErrorResponseLoggingMiddleware` in `src/Acme.Ticketing.Api/Middleware/ErrorResponseLoggingMiddleware.cs` and wire it in `UseApi` in `src/Acme.Ticketing.Api/DependencyInjection.cs` at the position in plan.md "Request flow" (outside the exception handler). After `next` it logs once, with the correlation ID, every response with status ≥ 400 (Warning for 4xx, Error for 5xx) unless `HttpContext.Items` holds the `ErrorLogged` marker set by `GlobalExceptionHandler`. One owner per error path: the handler logs exception-based errors (400 domain/FluentValidation, 404 not found, 409, 413, 500); the middleware logs the rest (400 from the validation filter and model binding, 404 unknown route, 405, 415 from `[Consumes]`, 504 timeout). Neither the validation filter nor the model-state factory logs. Confirm the request-logging line stays at Information for failed requests (research R10)
- [X] T093 [US6] Create `CorrelationIdDelegatingHandler` in `src/Acme.Ticketing.Api/Middleware/CorrelationIdDelegatingHandler.cs` and register it for every `HttpClient` through `ConfigureHttpClientDefaults` in `src/Acme.Ticketing.Api/DependencyInjection.cs` (FR-008)
- [X] T094 [US6] Create `SecurityHeadersMiddleware` in `src/Acme.Ticketing.Api/Middleware/SecurityHeadersMiddleware.cs`: sets `nosniff` on every response and `Cache-Control: no-store` on `/api/*` **in a `Response.OnStarting` callback**, which runs after the exception handler has cleared the headers and set its own `Cache-Control: no-cache,no-store`, and overwrites that value. Wire it directly after `CorrelationIdMiddleware` (plan.md "Request flow"), plus `UseHsts()`/`UseHttpsRedirection()` outside Development and `UseForwardedHeaders()` when `ForwardedHeaders:Enabled=true`, in `UseApi` in `src/Acme.Ticketing.Api/DependencyInjection.cs`. Bind `HttpsRedirectionOptions.HttpsPort` from `HttpsRedirection:HttpsPort` (range 1–65535 when set, `ValidateOnStart`) per `contracts/configuration.md`; keep the HSTS defaults, which skip `localhost` (`API-13`; research R15)
- [X] T095 [US6] Create `RequestLimitsOptions` (validated ranges from `contracts/configuration.md` `RequestLimits:*`) in `src/Acme.Ticketing.Api/Options/RequestLimitsOptions.cs` and `RequestBodyLimitMiddleware` in `src/Acme.Ticketing.Api/Middleware/RequestBodyLimitMiddleware.cs`: sets `IHttpMaxRequestBodySizeFeature.MaxRequestBodySize` when the feature is present and not read-only, and throws `BadHttpRequestException(…, 413)` when `Content-Length` exceeds `MaxRequestBodySizeBytes`, so `GlobalExceptionHandler` renders and logs it. This makes the limit hold under the in-memory test server, which ignores Kestrel options. In `src/Acme.Ticketing.Api/DependencyInjection.cs` wire the middleware in `UseApi` **after `UseRouting`** (plan.md "Request flow"). For the limit it uses the endpoint's `IRequestSizeLimitMetadata` (set by `[RequestSizeLimit]` or `[DisableRequestSizeLimit]`) when present, and `MaxRequestBodySizeBytes` otherwise, so later endpoints can override the limit (FR-019). Also set Kestrel `Limits.MaxRequestBodySize` as a backstop, and add request timeouts with a default policy of `TimeoutSeconds` and timeout status 504, rendered as ProblemDetails. Call `UseRequestTimeouts()` after `UseRouting` as well, so `[RequestTimeout]` on an endpoint overrides the default policy (`API-13`; clarification Q5)
- [X] T096 [US6] Create `OpenTelemetryOptions` (`OtlpEndpoint` absolute URI when set, `ServiceName` default `acme-ticketing-api`) in `src/Acme.Ticketing.Api/Options/OpenTelemetryOptions.cs` and `OpenTelemetrySetup` in `src/Acme.Ticketing.Api/Observability/OpenTelemetrySetup.cs`: tracing with AspNetCore + HttpClient instrumentation, runtime + ASP.NET Core metrics, service name + version resource, OTLP exporter only when `OtlpEndpoint` is set; call it from `AddApi` (`OBS-05`; research R14)
- [X] T097 [US6] Register Npgsql tracing (`ConfigureOpenTelemetryTracerProvider(b => b.AddNpgsql())`) in `src/Acme.Ticketing.Infrastructure/DependencyInjection.cs`, keeping provider instrumentation inside Infrastructure (`DAT-02`; research R14)
- [X] T098 [US6] Extend `StartupValidationTests` in `tests/Acme.Ticketing.IntegrationTests/Configuration/StartupValidationTests.cs` with failures for `RequestLimits:MaxRequestBodySizeBytes` and `RequestLimits:TimeoutSeconds` out of range, a relative `OpenTelemetry:OtlpEndpoint`, an invalid CIDR in `HealthChecks:InternalNetworks`, and `HttpsRedirection:HttpsPort` out of range (`CB-04`)

**Checkpoint**: Every error path, log line and trace is uniform and searchable by correlation ID.

---

## Phase 8: User Story 5 - Remove an event (Priority: P3)

**Goal**: Soft delete without a version; deleted events vanish from every read, list, count, update and delete, but the row is kept with deletion time and actor.

**Independent Test**: Create an event, `DELETE` → 204 with no body; row still in the database with `is_deleted = true`, `deleted_at`, `deleted_by = "system"`; `GET`, `PUT`, `DELETE` of the same ID → 404; not in list or `totalCount`.

### Tests for User Story 5 ⚠️ write first, confirm they fail

- [X] T099 [P] [US5] Create `EventServiceDeleteTests` in `tests/Acme.Ticketing.UnitTests/Application/Events/EventServiceDeleteTests.cs`: missing event → `NotFoundException` and no save; existing event → `Remove` then one save
- [X] T100 [P] [US5] Create `DeleteEventTests` in `tests/Acme.Ticketing.IntegrationTests/Events/DeleteEventTests.cs`: 204 with empty body; row retained with data-model.md `Event.IsDeleted` = true, `Event.DeletedAt` set, `Event.DeletedBy` = `"system"`, `Event.Version` incremented (SC-004); afterwards `GET` → 404, list excludes it and `totalCount` drops, `PUT` → 404, second `DELETE` → 404 with no further row change; unknown, malformed and other-tenant IDs → 404 (US5-1 to US5-3; `contracts/events-api.md` Delete)

### Implementation for User Story 5

- [X] T101 [US5] Add `DeleteAsync(Guid id, CancellationToken)` to `IEventService`/`EventService` in `src/Acme.Ticketing.Application/Events/`: load (filters hide deleted/foreign → `NotFoundException`) → `Remove` → `SaveChangesAsync`
- [X] T102 [US5] Add `DELETE {id:guid}` → `NoContent()` (204) to `src/Acme.Ticketing.Api/Controllers/V1/EventsController.cs`, with 404 in the documented responses (depends on T101)

**Checkpoint**: All six stories work; Events is the complete reference CRUD (FR-041).

---

## Phase 9: Polish & Cross-Cutting Concerns

**Purpose**: Documentation, compliance evidence, end-to-end validation and the negative "How to verify" checks.

- [X] T103 [P] Create `EventsOpenApiTests` in `tests/Acme.Ticketing.IntegrationTests/OpenApi/EventsOpenApiTests.cs`: the v1 document lists all 5 event operations with request schemas, `Envelope` success schemas and ProblemDetails error responses, and contains no `Event` (domain) schema (SC-011; `API-08`)
- [X] T104 [P] Create `src/Acme.Ticketing.Api/Acme.Ticketing.Api.http` covering every row of quickstart.md §4 and §5 with variables for host and event ID
- [X] T105 [P] Create `docs/architecture.md`: layer diagram (Mermaid) with dependency direction, request pipeline order, tenancy/soft-delete filters, concurrency flow, and Phase 2 seams (research R22) (`DEL-05`)
- [X] T106 [P] Create ADRs in `docs/adr/` (`0001-clean-architecture-and-composition-roots.md`, `0002-controllers-over-minimal-apis.md`, `0003-service-per-resource-without-mediator.md`, `0004-body-version-optimistic-concurrency.md`, `0005-named-query-filters-for-tenant-and-soft-delete.md`, `0006-database-provider-switch-and-migrations.md`, `0007-strict-utc-timestamps.md`, `0008-swashbuckle-with-asp-versioning.md`, `0009-test-stack-shouldly-archunitnet-respawn.md`, `0010-chiseled-image-and-gitleaks-cli.md`), each with context, decision, alternatives and consequences from research.md R1–R22 (`DEL-05`)
- [X] T107 Create `docs/compliance-report.md` listing every `Applies?: Yes` item in `backend-scaffold-checklist.md`: items in plan.md "Checklist items delivered by this feature" with result (Pass / Partial), implementing files and covering tests; Partial items state the remaining part and its feature; every other `Yes` item marked Pending with its scheduled feature (`OPS-04`)
- [X] T108 [P] Add to `README.md` a sample JSON log line from the Staging run, the trace-export steps (quickstart.md §6) and the health/docs URLs (`OBS-03`, `DEL-05`)
- [X] T109 [P] Update `CLAUDE.md` "What this repository is" with the build, format, test, coverage and migration commands from quickstart.md §7, replacing the "no application code yet" note
- [X] T110 Run quickstart.md §7 locally: `dotnet restore --locked-mode`, `dotnet format --verify-no-changes`, `dotnet build -c Release` (0 warnings), `dotnet test` with coverage (CI filter), then `dotnet test --filter "Category=Performance"` with the p95 results recorded in `docs/compliance-report.md` (SC-005), Domain + Application line coverage ≥ 80 %, `has-pending-model-changes` clean, `docker build` and non-root `docker inspect`; fix anything that fails (SC-009, SC-010)
- [X] T111 Run the negative checks in quickstart.md §7 table one at a time on a scratch branch (Domain → EF Core reference, mis-indented file, unused variable, dropped `CancellationToken`, package with a known High CVE, fake secret detected by gitleaks, failing unit test). For each, confirm the expected step fails **and** the `image` job does not run, revert, then delete the scratch branch locally and on the remote. Record the results in `docs/compliance-report.md` (`TST-05`, `CB-06`, `CB-07`, `OBS-06`, `SEC-08`, `TST-02`; SC-010)
- [X] T112 Run quickstart.md §1–§6 end to end from a fresh clone (time it against SC-001's 15 minutes), confirm every expected result, and update `docs/compliance-report.md` with the outcome

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: none. T008 depends on T002–T004.
- **Foundational (Phase 2)**: depends on Setup; blocks every story. Inside it: T014 after T012–T013; T017 after T009–T012, T015–T016; T022 after T017; T024 after T015–T023; T033 after T025–T032; T034 after T014, T024, T033; T039 after T034.
- **US1 (Phase 3)**: depends on Foundational only.
- **US2 (Phase 4)**: depends on Foundational only. Introduces `Event`, its migration and the controller.
- **US3, US4, US5**: each depends on US2 (the `Event` entity, `EventsController`, `EventService`, migration). They do not depend on each other; their integration tests create deleted or foreign rows directly in the database rather than through other stories' endpoints. US5's "PUT after delete → 404" assertion uses US4's endpoint, so run US5 after US4 or skip that one assertion until US4 lands.
- **US6 (Phase 7)**: depends on Foundational and US2; its 409 case (T086) uses US4's stale update.
- **Polish (Phase 9)**: depends on all stories.

### User Story Dependency Graph

```text
Setup → Foundational ─┬─► US1 (P1)
                      └─► US2 (P1) ─┬─► US3 (P2)
                                    ├─► US4 (P2) ─► US6 (P2, 409 case)
                                    │          └──► US5 (P3, PUT-after-delete case)
                                    └─► US5 (P3)
                         all ─► Polish
```

### Within Each User Story

- Tests first; confirm they fail.
- Domain → Application (commands, mapper, service) → Infrastructure (configuration, repository, migration) → Api (request DTO, validator, mapper, controller).
- Shared files are edited in sequence: `EventsController.cs`, `EventService.cs`, `EventsApiMapper.cs`, `Event.cs` and the three `DependencyInjection.cs` files are touched by several stories, so those tasks are not marked [P] against each other.

### Parallel Opportunities

- Setup: T003–T007 together.
- Foundational: T009–T013 (Domain + Application), T015–T016 and T018–T021 (Infrastructure), T025–T032 (Api plumbing), T035–T038 (settings and tests) each run in parallel within their group.
- US1: T040–T042 tests together; T043, T044, T046, T048–T051 together.
- US2: T053–T058 tests together; T060–T062 and T065–T066 together once T059 exists.
- US3, US4 and US5 can proceed in parallel by different developers after US2, provided edits to the shared files above are serialised.
- US6: T085–T089 tests together, with T090 alongside them; T093–T096 in sequence (all edit `src/Acme.Ticketing.Api/DependencyInjection.cs`).
- Polish: T103–T106, T108–T109 together.

---

## Parallel Example: User Story 2

```bash
# Tests first, all at once:
Task: "EventCreateTests in tests/Acme.Ticketing.UnitTests/Domain/Events/EventCreateTests.cs"
Task: "EventServiceCreateGetTests in tests/Acme.Ticketing.UnitTests/Application/Events/EventServiceCreateGetTests.cs"
Task: "CreateEventTests in tests/Acme.Ticketing.IntegrationTests/Events/CreateEventTests.cs"
Task: "GetEventTests in tests/Acme.Ticketing.IntegrationTests/Events/GetEventTests.cs"
Task: "MigrationTests in tests/Acme.Ticketing.IntegrationTests/Persistence/MigrationTests.cs"
Task: "DevDataSeederTests in tests/Acme.Ticketing.IntegrationTests/Persistence/DevDataSeederTests.cs"

# After Event.cs (T059), in parallel:
Task: "EventConfiguration in src/Acme.Ticketing.Infrastructure/Persistence/Configurations/EventConfiguration.cs"
Task: "IEventRepository + EventRepository"
Task: "CreateEventCommand, EventResponse, EventMapper in src/Acme.Ticketing.Application/Events/"
Task: "CreateEventRequest + validator in src/Acme.Ticketing.Api/Contracts/Events/"
Task: "EventsApiMapper in src/Acme.Ticketing.Api/Mapping/EventsApiMapper.cs"
```

## Parallel Example: User Story 6

```bash
Task: "CorrelationIdTests in tests/Acme.Ticketing.IntegrationTests/Observability/CorrelationIdTests.cs"
Task: "ErrorFormatTests in tests/Acme.Ticketing.IntegrationTests/Observability/ErrorFormatTests.cs"
Task: "LoggingTests in tests/Acme.Ticketing.IntegrationTests/Observability/LoggingTests.cs"
Task: "SecurityHeadersTests in tests/Acme.Ticketing.IntegrationTests/Observability/SecurityHeadersTests.cs"
Task: "TracingTests in tests/Acme.Ticketing.IntegrationTests/Observability/TracingTests.cs"
```

---

## Implementation Strategy

### MVP First (US1 + US2)

1. Phase 1 Setup, then Phase 2 Foundational.
2. Phase 3 (US1): healthy service, docs page, compose, CI, image. **Validate** with quickstart.md §1–§3 and a green CI run.
3. Phase 4 (US2): create and get events. **Validate** with the first rows of quickstart.md §4.
4. Stop and review: this is the smallest increment that proves every layer, the tenant filter and the HTTP contract.

### Incremental Delivery

1. US3 (list) → US4 (update + concurrency) → US6 (correlation, errors, logs, tracing, headers, limits) → US5 (delete), validating each story's Independent Test before the next.
2. Update `docs/compliance-report.md` as each checklist item's "How to verify" step passes, not only in Polish.
3. Polish: docs, ADRs, the full quickstart run and the negative checks.

### Notes

- [P] = different files, no dependency on an incomplete task.
- Commit after each task or logical group using the CLAUDE.md commit format.
- No Phase 2/3 deferred code (queue, cache, storage, notifications, real-time, service-to-service auth, deployment) belongs in this feature (research R22).
- Authentication, rate limiting, CORS, the action audit trail and `TST-04` are feature 002; endpoints stay anonymous here (plan.md Complexity Tracking).

---

## Phase 10: Convergence

- [X] T113 Make every successful update increment `Version` and stamp `UpdatedAt`/`UpdatedBy`, even when the submitted values equal the stored ones: today `EventService.UpdateAsync` in `src/Acme.Ticketing.Application/Events/EventService.cs` leaves an unchanged entity `Unchanged`, so `AuditVersionInterceptor` skips it, no versioned `UPDATE` runs, the response keeps the old version, a resend with the same version gets 200 instead of 409, and two racing unchanged-value PUTs both succeed. Mark the loaded entity modified before saving (for example through `IRepository<T>.Update`), so the interceptor increments the version and the database concurrency check runs. Add a unit test in `tests/Acme.Ticketing.UnitTests/Application/Events/EventServiceUpdateTests.cs`, and integration tests in `tests/Acme.Ticketing.IntegrationTests/Events/UpdateEventTests.cs` and `UpdateConcurrencyTests.cs`: an unchanged-value PUT with `version: 1` → 200 with `version: 2` and a later `updatedAt`; resending it → 409 with no row change; two parallel unchanged-value PUTs with the same version → exactly one 200 and one 409, final `version` 2, per FR-027, FR-014, US4/AC1, US4/AC3, clarification Q1, data-model.md `Event.Version` (contradicts)
- [X] T114 Record the GitHub Actions results for `main` in `docs/compliance-report.md`. The report says the pipeline "has not run yet (nothing has been pushed)", but `main` is on `origin` and a Dependabot pull request has been merged. Review the latest `ci` run (`build-test`, `security`, `image`): promote `CB-06`, `CB-07`, `SEC-08`, `TST-02` and `DEL-02` from **Pass (local)** to **Pass** if they passed, or record and fix the failures. Then update the "Commit evidence" note and the summary counts, per OPS-04, constitution VII (`docs/compliance-report.md` kept current) (partial)
- [X] T115 Review the forwarded-headers setup in `src/Acme.Ticketing.Api/DependencyInjection.cs`. It forwards `X-Forwarded-Host`, and it trusts every proxy by clearing `KnownIPNetworks`/`KnownProxies`, but research R15 and `contracts/configuration.md` only ask for the original scheme and client address. With `ForwardedHeaders:Enabled=true`, a caller that reaches the container directly can set the host used in the `Location` and HTTPS-redirect URLs, and can set the client address that `HealthChecks:InternalNetworks` uses to decide who sees detailed health output. Either drop `XForwardedHost` and restrict trusted proxies (for example with a validated `ForwardedHeaders:KnownNetworks` setting added to `contracts/configuration.md` and the README configuration table), or record the justification in an ADR. Add an integration test showing that a spoofed `X-Forwarded-For` from an untrusted address does not unlock the detailed health JSON, per FR-006, FR-019, research R15 (unrequested)

---

## Phase 11: Convergence

- [X] T116 Make `DELETE` ignore concurrent changes, as FR-028 and the Delete contract require. Today the soft delete still checks the version: `SoftDeleteInterceptor` turns the delete into a `Modified` entry, so EF Core's `UPDATE … WHERE version = <loaded version>` runs with the concurrency token, and any save that commits between the delete's load and its save makes the delete fail with `DbUpdateConcurrencyException`, which `UnitOfWork` turns into 409 "The event was changed by someone else". Two racing `DELETE`s on the same event therefore return one 204 and one 409 instead of 204 and 404 (FR-014, US5/AC3), and a `DELETE` that races a `PUT` can return 409, a status the contract doesn't allow for delete (204/404 only). Fix it in `src/Acme.Ticketing.Application/Events/EventService.cs` and/or persistence. Either reload after a conflict on delete and retry (the filters hide an already-deleted row, so that case becomes `NotFoundException`), or soft-delete with a tenant-filtered conditional update on `NOT is_deleted` that still increments `Version` and sets `DeletedAt`/`DeletedBy`/`UpdatedAt`/`UpdatedBy`. Add integration tests in `tests/Acme.Ticketing.IntegrationTests/Events/DeleteEventTests.cs` (or a new `DeleteConcurrencyTests.cs`): repeated iterations of two parallel `DELETE`s → exactly one 204 and one 404, with `version` incremented once; a parallel `PUT` + `DELETE` → the `DELETE` always returns 204 and the event ends up deleted. Add a unit test in `EventServiceDeleteTests.cs` if the retry lives in the service. Per FR-028, FR-014, US5/AC3, `contracts/events-api.md` Delete, clarification Q3 (contradicts)
- [X] T117 Bring `docs/compliance-report.md` up to the current code. The "Verification results" table still lists 50 unit and 131 integration tests (TST-03 also says 131), but the suite now has 51 unit, 7 architecture and 138 integration tests after T113 and T115. The GitHub Actions row is for `8ae15eb`, which is older than the T113/T115 changes, and local `main` is 3 commits ahead of `origin/main`. Update the counts. After those commits are pushed, record the `ci` run for the new head commit (`build-test`, `security`, `image`) and confirm that `CB-06`, `CB-07`, `SEC-08`, `TST-02` and `DEL-02` stay **Pass**, or record and fix any failures. Per OPS-04, constitution VII (`docs/compliance-report.md` updated whenever an item is completed) (partial)
- [X] T118 Resolve the drift between the logging formatter and the design documents. Research R12 and T091 specify `RenderedCompactJsonFormatter` (Serilog.Formatting.Compact), but `src/Acme.Ticketing.Api/Observability/LoggingSetup.cs` writes JSON with a `Serilog.Expressions` `ExpressionTemplate`, a package not named in plan.md "Technical Context". `Serilog.Formatting.Compact` is still referenced in `src/Acme.Ticketing.Api/Acme.Ticketing.Api.csproj` and `Directory.Packages.props` but is no longer used. Keep the expression template, because compact JSON leaves out `@l` for Information and OBS-03 needs the level on every line: record the reason and the package in `specs/001-foundation-events-crud/research.md` R12 and the README/architecture logging notes, and remove the unused `Serilog.Formatting.Compact` reference (a deliberate restore that updates the lock files). Alternatively, switch back to the planned formatter with an enricher that guarantees the level. `LoggingTests` must keep passing. Per plan: Primary Dependencies, research R12, T091 (unrequested)

---

## Phase 12: Convergence

- [X] T119 Make the checklist rows in `docs/compliance-report.md` match its own "Verification results" table and the current suite. The `TST-01` row still says "50 tests" (the suite and the verification table have 55 unit tests), and the `TST-02` row still says "87.4 %" (the verification table records 88.1 % Domain + Application line coverage). Update both rows from a fresh `dotnet test` + ReportGenerator run, and check that every other count or percentage in the item tables matches the verification table. Leave the negative-check results (for example "1 of 50 fails") as they were recorded at the time, per OPS-04, constitution VII (`docs/compliance-report.md` updated whenever an item is completed) (partial)

---

## Phase 13: Convergence

- [X] T120 Add an integration test for US3/AC3 as one combined request against the real database. Today `ListEventsTests` in `tests/Acme.Ticketing.IntegrationTests/Events/ListEventsTests.cs` checks the title filter, the start range and each sort on their own, and the only combined query is in `EventServiceListTests`, which passes it to a substituted repository, so the SQL that applies all of them together is never checked. Seed events that cover every case: a title match inside the range, a title match before and after the range, a non-matching title inside the range, and two matches with the same start. Then request `?title=<text>&startsFrom=…&startsTo=…&sort=startsAt` and `sort=-startsAt`. Assert that only the matching events come back, in start order (and reverse), with ties broken by `id` ascending, that `meta.totalCount` counts only the matches, and that a repeated request returns the same order, per US3/AC3, SC-009, FR-026 (partial)
- [X] T121 Document the 504 timeout response in the OpenAPI document. `contracts/common-http.md` lists 504 (request timeout, `RequestLimits:TimeoutSeconds`) as a ProblemDetails response every endpoint can return, and `ErrorFormatTests.Request_timeout_504` proves it, but `ProblemDetailsOperationFilter` in `src/Acme.Ticketing.Api/OpenApi/ProblemDetailsOperationFilter.cs` only adds 400/404/405/409/413/415/500, so the docs page leaves it out. Add 504 to the filter and to `ErrorStatuses` in `tests/Acme.Ticketing.IntegrationTests/OpenApi/EventsOpenApiTests.cs`, and update the status list in research R11, per FR-018, US1/AC5, `contracts/common-http.md` "Error format" (partial)

---

## Phase 14: Convergence

- [X] T122 Fix the error-response count in `docs/adr/0008-swashbuckle-with-asp-versioning.md` "Consequences": it still says the ProblemDetails filter adds "all seven error responses" to every operation, but since T121 `ProblemDetailsOperationFilter` adds eight (400/404/405/409/413/415/500/504), as the same ADR's Decision section and research R11 already say. Make the wording match the filter, per T121, DEL-05 (ADRs kept accurate), research R11 (partial)

---

## Phase 15: Convergence

- [X] T123 Make a very large `page` return an empty page instead of a 500. `EventRepository.SearchAsync` in `src/Acme.Ticketing.Infrastructure/Persistence/Repositories/EventRepository.cs` (and `PageRequest.Skip` in `src/Acme.Ticketing.Application/Common/PageRequest.cs`) compute the offset as `(Page - 1) * PageSize` in unchecked `int` arithmetic, and the validator only requires `page ≥ 1`. So `GET /api/v1/events?page=2147483647` (page size 20) wraps to `OFFSET -40`, PostgreSQL rejects it, and the caller gets 500 instead of the empty list with correct `meta` that the edge case requires for "a page number beyond the last page". Compute the offset without overflow (for example in `long`, and return no items without querying when the offset is past `totalCount`), or cap `page` in `ListEventsRequestValidator` with a 400 naming `page`. Pick one, record it in `contracts/events-api.md` List, and add an integration test in `tests/Acme.Ticketing.IntegrationTests/Events/ListEventsTests.cs` for `page=2147483647` with the default and maximum page sizes. If the offset is clamped, add a unit test for it. Per Edge Cases (page beyond the last page), FR-025, US3/AC4 (contradicts)
