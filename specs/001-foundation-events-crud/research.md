# Research: Foundation + Events CRUD

**Feature**: 001-foundation-events-crud | **Date**: 2026-11-29

Every decision below takes its stack from the configuration.md **Effective Answer** column (via the
constitution's Technology Stack table). Where configuration leaves a choice open (a library, a
pattern, a default value), the decision and the alternatives are recorded here. Nothing here
introduces an alternative to an Effective Answer.

---

## R1. Runtime, SDK pinning and solution layout

- **Decision**: Target `net10.0` (.NET 10, the current LTS; .NET 11 released 2026-11 is STS). Pin
  the SDK in `global.json` to `10.0.100` with `rollForward: latestFeature`. Solution
  `Acme.Ticketing.slnx` with `src/` (Domain, Application, Infrastructure, Api) and `tests/`
  (UnitTests, IntegrationTests, ArchitectureTests).
- **Rationale**: `L01`/`L02` = C# / current LTS. `latestFeature` accepts any 10.0.x SDK feature band
  but never silently builds with 11, so CI and developers use the same compiler (`CB-01`).
- **Alternatives considered**: `net11.0` (not LTS, violates `L02`); `rollForward: latestMajor`
  (would let SDK 11 build, which removes the pin).
- **Environment note**: the README lists the .NET 10 SDK as a prerequisite. Feature 001 was built
  and verified with SDK 10.0.404, which `rollForward: latestFeature` accepts.

## R2. API style inside ASP.NET Core: controllers vs minimal APIs

- **Decision**: Controllers (`[ApiController]`), one `EventsController`.
- **Rationale**: Mature integration with `Asp.Versioning.Mvc` + ApiExplorer for the per-version
  OpenAPI documents (`API-02`, `API-03`), a global result filter to apply the envelope in one place
  (`API-05`), a global action filter to run FluentValidation before the action (`API-04`), and
  `[ApiController]` client-error mapping to ProblemDetails for 400/404/405/415 (`API-06`). It is
  also the pattern later features copy (`API-01`).
- **Alternatives considered**: Minimal APIs with endpoint filters. They're viable, but envelope and
  validation would need per-group filter wiring, and the versioned-OpenAPI story is less proven.

## R3. Application layer pattern

- **Decision**: One application service per resource (`IEventService` / `EventService`) whose
  methods take command/query records (`CreateEventCommand`, `UpdateEventCommand`,
  `ListEventsQuery`, …) and return response models. No mediator library.
- **Rationale**: Minimal ceremony, easy to unit test with NSubstitute (`TST-01`), and keeps the
  request DTO → command → entity → response DTO flow explicit (`A03`, `API-08`). MediatR has been
  commercially licensed since v13, and the benefit (pipeline behaviours) is covered here by the API
  validation filter and the central exception handler.
- **Alternatives considered**: MediatR or a hand-rolled `ICommandHandler<T>` dispatcher (more
  types per use case and no requirement that needs them yet).

## R4. Validation placement

- **Decision**: Request DTOs (`CreateEventRequest`, `UpdateEventRequest`, `ListEventsRequest`) and
  their FluentValidation validators live in the Api layer. A global `ValidationActionFilter`
  resolves `IValidator<T>` for every action argument and returns a 400 ProblemDetails with
  camelCase field keys (`errors.title`) before the action runs. The domain enforces the same
  business rules again (title rules, end after start, start not in the past) and throws
  `DomainValidationException(field, message)`, which the central handler maps to the same 400 shape.
- **Rationale**: Matches `API-04` (validate the DTO before business logic, and enforce rules in
  the domain too) and FR-015. The `FluentValidation.AspNetCore` auto-validation package is
  deprecated, so a ~40-line filter replaces it.
- **Alternatives considered**: Validators on Application commands (validation would run after DTO
  mapping, i.e. not "before business logic" at the HTTP boundary).

## R5. Strict timestamps (clarification Q2)

- **Decision**: All timestamps are `DateTimeOffset`, normalised to UTC (`offset +00:00`) and
  truncated to whole microseconds inside the domain before saving. JSON bodies use a
  `StrictUtcDateTimeOffsetConverter`: it accepts ISO 8601 with `Z` or an explicit offset, rejects
  values with no offset (`JsonException` → 400 naming the field), and always writes `...Z`. Query
  string values (`startsFrom`, `startsTo`) go through a matching `StrictDateTimeOffsetModelBinder`.
- **Rationale**: By default `System.Text.Json` and model binding read an offset-less value as
  *local time*, which would silently accept ambiguous input. Microsecond truncation matches
  PostgreSQL `timestamptz` precision, so a value read back equals the value returned at creation.
- **Alternatives considered**: Accepting offset-less values as UTC (silently wrong for clients in
  other zones); keeping the original offset (rejected in clarification Q2).

## R6. Identifiers

- **Decision**: `Guid.CreateVersion7()` assigned in the domain base entity (`D04`). Routes use the
  `{id:guid}` constraint, so a malformed identifier matches no route and becomes the standard 404
  (spec edge case "invalid format → not found").
- **Alternatives considered**: Database-generated IDs (provider-specific, and the ID is not known
  before saving).

## R7. Optimistic concurrency (provider-neutral) and how the version travels

- **Decision**: The base entity has `long Version`, configured as an EF Core concurrency token and
  incremented by a `SaveChanges` interceptor on every insert/update. The current value is returned
  as `version` (integer) in every event response. `PUT` takes the version **in the request body**
  (`version`, required). The service compares it with the loaded entity (mismatch →
  `ConflictException`) and also sets it as the token's original value, so a race between two
  requests holding the same version ends in `DbUpdateConcurrencyException` → 409 for the loser.
  A stale or resent update always gets 409 (clarification Q1). `DELETE` takes no version
  (clarification Q3) and ignores concurrent changes (FR-028): its soft-delete save still runs the
  versioned `UPDATE`, so the version stays monotonic, but when that save loses a race the service
  discards the pending change (`IUnitOfWork.DiscardChanges`) and starts again from the current row,
  up to 5 attempts. If the winner was another delete, the reload finds nothing → 404, so racing
  deletes give 204 + 404 and a delete racing a `PUT` still gives 204.
- **Rationale**: `D07` = optimistic; `DAT-04` requires 409 on stale update. An app-managed counter
  works on any provider (PostgreSQL `xmin` and SQL Server `rowversion` are provider-specific, which
  `D01`/`DAT-02` forbid outside Infrastructure). A body field keeps the PUT self-contained and maps
  "missing version" naturally to a 400 field error (spec edge case).
- **Alternatives considered**: `ETag` + `If-Match` (the standard result for a stale precondition
  is 412, but constitution/`DAT-04` and the spec require 409; a missing header would be 428, not
  the 400 field error the spec asks for); a GUID token (works, but harder to read in logs and
  tests).

## R8. Soft delete and organizer (tenant) scoping

- **Decision**:
  - `Event` implements `ISoftDeletable` (`IsDeleted`, `DeletedAt`, `DeletedBy`) and `ITenantOwned`
    (`TenantId`). The base repository's `Remove` marks the entity deleted; a `SaveChanges`
    interceptor turns `EntityState.Deleted` into an update that sets the three fields for any
    `ISoftDeletable` (`D05`: soft delete for Events).
  - Two **named query filters** (EF Core 10) on every `ITenantOwned` / `ISoftDeletable` entity:
    `Tenant` (`TenantId == tenantContext.TenantId`) and `SoftDelete` (`!IsDeleted`). Named filters
    can be disabled one at a time when a reviewed case needs it.
  - The tenant comes from `ITenantContext` (Application abstraction). In 001,
    `ConfiguredTenantContext` returns `Tenancy:DefaultTenantId` from validated settings. The
    interceptor stamps `TenantId` on insert; the request never carries it (FR-022).
  - The actor comes from `ICurrentUser`. In 001, `SystemCurrentUser` returns `"system"`.
- **Rationale**: Constitution II (shared DB + `TenantId`, EF global filter) and FR-040: in 002 only
  the two implementations are replaced (claims-based), with no change to Domain, service or
  controller code. The column is named `tenant_id` now, so no data migration is needed later
  beyond registering the default organizer as a tenant.
- **Alternatives considered**: An `OrganizerId` column renamed in 002 (needs a migration and touches
  every query); a single combined filter (can't bypass soft delete without also bypassing tenancy).

## R9. Database provider neutrality and migrations

- **Decision**: `Database:Provider` (text, default `PostgreSql`, parsed into the `DatabaseProvider`
  enum; binding it as text lets an unsupported value fail options validation with a message naming
  the key, instead of a binder exception) + `Database:ConnectionString`.
  One `switch` in `Infrastructure/Persistence/DatabaseProviderExtensions.cs` calls `UseNpgsql`.
  Only PostgreSQL is implemented in 001. Any other value fails options validation at startup with
  a clear message. EF Core migrations live in `Infrastructure/Persistence/Migrations`. Table and
  column names use snake_case via `EFCore.NamingConventions`.
- **Applying migrations**: Development applies pending migrations at startup when
  `Database:ApplyMigrationsOnStartup=true` (set only in `appsettings.Development.json`). Options
  validation rejects `true` in Production (`DAT-03`). Integration tests call `MigrateAsync` on an
  empty Testcontainers database. CI runs `dotnet ef migrations has-pending-model-changes` and
  builds an `efbundle` artifact for the future deploy step (OPS-01, Phase 3).
- **Rationale**: Satisfies `D01`/`DAT-02`: switching provider means adding a `case` and a migrations
  folder inside Infrastructure, with no change elsewhere. Building a second provider now would
  double the integration test matrix for no Phase 1 requirement. The ADR records how to add one.
- **Alternatives considered**: Implementing SQL Server now (cost without demand); raw SQL
  migrations (`D03` = ORM migrations).

## R10. Response envelope and error format

- **Decision**:
  - `Envelope<T> { data, meta }`. A global `EnvelopeResultFilter` wraps every 2xx `ObjectResult`
    that isn't already an envelope or ProblemDetails. `PagedResult<T>` becomes
    `data = items, meta = { page, pageSize, totalCount, totalPages }`. 204, redirects and health
    endpoints are untouched (`API-05`). OpenAPI documents the envelope via
    `[ProducesResponseType<Envelope<EventResponse>>]`.
  - `AddProblemDetails` with `CustomizeProblemDetails` adds `traceId` (W3C trace ID of the current
    `Activity`) and `correlationId` to **every** ProblemDetails, including those from
    `[ApiController]` client-error mapping and from `UseStatusCodePages` (unknown route 404, 405
    and the timeout status). A 413 comes through the exception handler (R15).
  - `GlobalExceptionHandler : IExceptionHandler` maps `DomainValidationException` and
    `FluentValidation.ValidationException` → 400, `NotFoundException` → 404, `ConflictException`
    → 409, `BadHttpRequestException` → its status code (413, 400 for malformed bodies), and
    anything else → 500 "An unexpected error occurred". Database failures reach it as
    `ConflictException`: Infrastructure's `UnitOfWork` translates `DbUpdateConcurrencyException`
    and unique or check constraint `DbUpdateException`s, so the Api layer never sees provider
    exception types (`DAT-02`). Outside Development, detail
    never contains exception messages, stack traces or SQL (`API-07`).
  - **Logged exactly once**: the handler logs 4xx at Warning and 5xx at Error, with correlation ID.
    The built-in exception-handler diagnostics are suppressed for handled exceptions
    (`ExceptionHandlerOptions.SuppressDiagnosticsCallback`) and the handler sets an `ErrorLogged`
    marker in `HttpContext.Items`. Every other error response (400 from the validation filter and
    model binding, unknown route 404, 405, 415, 504) is logged once by an
    `ErrorResponseLoggingMiddleware` outside the exception handler, which skips marked requests.
    A status-code-pages hook would miss the 400 and 415 responses, because `[ApiController]`
    already gives them a body. Serilog request logging writes
    one Information access line per request, never at Warning or above.
- **Alternatives considered**: Hand-building envelopes in each action (`API-05` forbids it);
  Result-pattern returns instead of exceptions (the checklist example and constitution describe a
  central exception mapper; Result types would add a second error path).

## R11. API versioning and documentation

- **Decision**: `Asp.Versioning.Mvc` + `Asp.Versioning.Mvc.ApiExplorer`. Routes are
  `api/v{version:apiVersion}/events`, `DefaultApiVersion = 1.0`, `ReportApiVersions = true`
  (`api-supported-versions` header). The OpenAPI documents come from
  `Swashbuckle.AspNetCore` (SwaggerGen + SwaggerUI), one document per ApiExplorer group (`v1`),
  at `/swagger/v1/swagger.json`, and the UI at `/swagger` has a version drop-down. A `Bearer`
  security scheme is **defined but not applied** to operations (placeholder that 002 applies).
  An operation filter adds ProblemDetails responses (400/404/405/409/413/415/500/504) to every
  operation. UI and document are mapped only when the environment is Development or
  `ApiDocs:Enabled=true` (`API-03`, FR-018).
- **Rationale**: `API05` = OpenAPI + Swagger UI. Swashbuckle's ApiExplorer integration with
  Asp.Versioning is the well-trodden path for per-version documents.
- **Alternatives considered**: `Microsoft.AspNetCore.OpenApi` (built-in) + Swagger UI only
  (workable, but per-version document wiring with Asp.Versioning is less documented); Scalar
  (`API05` names Swagger UI).

## R12. Correlation ID, logging and masking

- **Decision**:
  - `CorrelationIdMiddleware` (first in the pipeline): reads `X-Correlation-ID`. If it's absent or
    invalid (over 128 chars, or characters outside `[A-Za-z0-9._:-]`, to prevent log injection),
    it generates one (`Guid.CreateVersion7().ToString("N")`). It stores the value in the scoped
    `ICorrelationContext`, pushes `CorrelationId` into the Serilog `LogContext`, tags the current
    `Activity`, and writes the response header via `OnStarting`. A
    `CorrelationIdDelegatingHandler` is added to all `HttpClient`s through
    `ConfigureHttpClientDefaults` (FR-008; no outbound calls exist yet).
  - Serilog (`O01`) configured once in the Api layer: console sink, one JSON object per line
    outside Development, readable text in Development. The JSON is written by a
    `Serilog.Expressions` `ExpressionTemplate` (`LoggingSetup.JsonTemplate`), not the originally
    planned `RenderedCompactJsonFormatter`: compact JSON leaves out `@l` for Information events,
    and `OBS-03` needs the level on every line. The template also names the W3C IDs `TraceId` /
    `SpanId` instead of compact JSON's `@tr` / `@sp`. `Serilog.Formatting.Compact` is not referenced
    directly (it only arrives transitively through `Serilog.AspNetCore`). Enrichers: `Environment`, `Version`
    (assembly informational version), `UserId` (from `ICurrentUser`), plus `TraceId`/`SpanId`
    (Serilog 4 captures them from `Activity`). `Microsoft.*` and `System.*` overridden to Warning.
    `Microsoft.Hosting.Lifetime` stays at Information.
  - Masking (`SEC-05`): a `SensitiveDataDestructuringPolicy` plus an enricher replace values of
    properties whose names match a configurable list (`Password`, `Secret`, `Token`,
    `Authorization`, `Cookie`, `Email`, `Phone`, `CardNumber`, …; case-insensitive) with `***`.
    No HTTP body or header logging middleware is enabled.
- **Rationale**: `O03` = `X-Correlation-ID`; `OBS-01`–`OBS-03`; spec FR-007–FR-009.
- **Alternatives considered**: `Destructurama.Attributed` (needs an attribute on every DTO, and
  forgetting one leaks data; name-based masking is safer by default).

## R13. Health checks (SC-007)

- **Decision**: `/health/live` (no checks; always 200 while the process runs) and `/health/ready`
  (EF Core `AddDbContextCheck<TicketingDbContext>`, tagged `ready`, registration timeout 5 s).
  Response: plain `Healthy`/`Unhealthy` text by default. A detailed JSON writer is used only when
  the caller's IP is in `HealthChecks:InternalNetworks` (default: loopback only). Health endpoints
  are outside `/api/v1` and exempt from the envelope. The connection string sets a 5 s connect
  timeout in the README/example, so readiness flips within the 10 s target.
- **Rationale**: `O04`, `OBS-04`, FR-006. The EF Core check is provider-neutral. Npgsql's pool
  reconnects on its own once the database returns (no restart).
- **Alternatives considered**: A separate management port for detailed output (more container and
  ops wiring than the MVP needs).

## R14. Tracing (`OBS-05`, FR-050)

- **Decision**: OpenTelemetry with AspNetCore and HttpClient instrumentation, and runtime + ASP.NET
  Core metrics, in the Api layer. Database spans come from `Npgsql.OpenTelemetry` (`AddNpgsql()`),
  registered **in Infrastructure** via `ConfigureOpenTelemetryTracerProvider`, so provider-specific
  code stays there. The OTLP exporter is added only when `OpenTelemetry:OtlpEndpoint` is set (off by
  default). Service name `acme-ticketing-api`, plus a version resource attribute.
- **Local viewing**: `docker-compose.yml` has an optional `tracing` profile with the .NET Aspire
  dashboard (OTLP receiver + UI). `docker compose up -d` without the profile still starts only
  PostgreSQL (spec US1-1, `DEL-01`).
- **Verification**: an integration test registers the in-memory exporter, calls `GET
  /api/v1/events/{id}`, and asserts one trace with a server span and a child database span.
- **Alternatives considered**: `OpenTelemetry.Instrumentation.EntityFrameworkCore` (still
  prerelease, and the Npgsql instrumentation is stable).

## R15. Security headers and request limits (`API-13`, FR-019, clarification Q5)

- **Decision**: Outside Development, `UseHsts()` + `UseHttpsRedirection()`. In containers behind a
  TLS-terminating proxy, `ForwardedHeaders` is enabled from settings. It reads only
  `X-Forwarded-For` and `X-Forwarded-Proto` (not `X-Forwarded-Host`), and trusts only the proxies
  in `ForwardedHeaders:KnownNetworks`, which startup validation requires when forwarding is on, so
  a caller that reaches the container directly can't choose the client address that decides who
  sees detailed health output, or the scheme and host used in redirects and `Location`. A small
  `SecurityHeadersMiddleware` sets `X-Content-Type-Options: nosniff` on every response, and
  `Cache-Control: no-store` on every `/api/*` response (organizer data). A
  `RequestBodyLimitMiddleware` enforces `RequestLimits:MaxRequestBodySizeBytes` (default 1 048 576):
  it sets `IHttpMaxRequestBodySizeFeature` and rejects an oversize `Content-Length` with a 413
  `BadHttpRequestException`, so the limit also holds under the in-memory test server, which ignores
  Kestrel options. Kestrel `Limits.MaxRequestBodySize` is set to the same value as a backstop. Request
  timeouts middleware has a default policy of `RequestLimits:TimeoutSeconds` (default 30) and
  timeout status 504, which status code pages render as ProblemDetails. Body-limit and timeout
  middleware run after routing so per-endpoint metadata (`[RequestSizeLimit]`, `[RequestTimeout]`)
  can override the defaults, as FR-019 allows. The body-limit middleware sets the feature to the
  effective limit, which also raises or lowers Kestrel's limit for that request. The security
  headers middleware runs right after the correlation middleware and sets its headers in
  `Response.OnStarting`. The exception handler clears response headers and sets
  `Cache-Control: no-cache,no-store`, and a callback registered earlier runs later, so it restores
  `nosniff` and `no-store`.
- **Note**: the request-timeouts middleware does not fire while a debugger is attached; the
  integration test runs without one.

## R16. Mapping (`A03`, `API-08`)

- **Decision**: Riok.Mapperly. `EventsApiMapper` (Api) maps request DTOs to commands/queries.
  `EventMapper` (Application) maps `Event` to `EventResponse`. **Command → entity goes through the
  domain factory/methods** (`Event.Create(...)`, `event.Update(...)`) rather than a generated
  mapper, because those methods enforce the invariants (FR-015) and need the clock. Constitution
  v1.1.0 principle I and the API-08 evidence note require exactly this.
- **Alternatives considered**: Mapperly constructor mapping into the entity (skips invariant checks
  or duplicates them).

## R17. List queries: filtering, sorting, unknown parameters

- **Decision**: `GET /api/v1/events?page&pageSize&title&startsFrom&startsTo&sort`. `sort` is one
  field from `title | startsAt | createdAt`, with a `-` prefix for descending; the default is
  `startsAt`. Every order appends `Id` ascending as the tie-break. `title` filter: trimmed,
  case-insensitive contains, via `ToLower().Contains(...)` (translates on every relational
  provider). `startsFrom`/`startsTo` are inclusive, and `startsFrom <= startsTo` is required.
  Unknown query parameter names are rejected with 400 by a reusable
  `[AllowedQueryParameters(...)]` filter (FR-026: "any filter … not on this allow-list"). Total
  count and the page are fetched in two queries.
- **Indexes**: `(tenant_id, starts_at, id)` and `(tenant_id, created_at, id)`. Title search is a
  scan within one tenant, which is acceptable at the SC-005 volume (10 000 rows).
- **Alternatives considered**: PostgreSQL `ILIKE`/trigram index (provider-specific; revisit if
  volumes grow); multi-field sort (not required).

## R18. Configuration and secrets (`CB-04`, `CB-05`)

- **Decision**: Typed options with DataAnnotations + `ValidateOnStart()`: `DatabaseOptions`,
  `TenancyOptions`, `RequestLimitsOptions`, `ApiDocsOptions`, `OpenTelemetryOptions`,
  `HealthCheckOptions`, `LoggingMaskOptions`. A failure stops startup with
  `OptionsValidationException` naming the key. Local secrets: `dotnet user-secrets` for
  `Database:ConnectionString`, and a git-ignored `.env` for Docker Compose
  (`POSTGRES_PASSWORD`), with `.env.example` committed. No secret appears in any `appsettings*.json`
  or Dockerfile.

## R19. Testing stack (`T01`–`T05`, `TST-01/02/03/05`)

- **Decision**:
  - xUnit v3 (`xunit.v3`) + NSubstitute (`T01`, `T02`). Assertions: Shouldly (MIT). FluentAssertions
    v8 is commercially licensed.
  - `Acme.Ticketing.UnitTests`: domain rules and `EventService` with a mocked `IEventRepository` /
    `IUnitOfWork` / `TimeProvider` (`FakeTimeProvider`).
  - `Acme.Ticketing.IntegrationTests`: `WebApplicationFactory<Program>` + `Testcontainers.PostgreSql`
    (`T03`), one container per test run, Respawn to reset between tests, migrations applied with
    `MigrateAsync`. Test parallelization is disabled for this project, because a shared database
    with resets between tests is not safe for parallel test classes. The readiness-outage test uses
    its own container on a fixed host port, so stopping it doesn't affect other tests and the
    connection string survives the restart. A test-only controller (added as an application part in the test host) provides
    "throw", "slow" and "echo body" endpoints for the 500, timeout and 413 cases. An in-memory
    Serilog sink captures log events for the "logged once" and masking assertions.
  - `Acme.Ticketing.ArchitectureTests`: ArchUnitNET (`TngTech.ArchUnitNET.xUnitV3`, or the core
    `TngTech.ArchUnitNET` package with plain asserts if the v3 adapter version lags) for layer
    dependency rules, plus a source-text test that `Program.cs` contains only the layer
    registration calls (`CB-03`).
  - Coverage: `coverlet.collector` → Cobertura → ReportGenerator HTML artifact. A CI step reads
    ReportGenerator's `Summary.json`, filtered to Domain + Application, and fails below 80 % line
    coverage (`T05`, `TST-02`).
- **Alternatives considered**: NetArchTest (stale upstream); FluentAssertions (licence).

## R20. CI pipeline, scanning and container image (`CB-06`, `SEC-08`, `TST-02`, `DEL-02`)

- **Decision**: GitHub Actions (`origin` is GitHub), `.github/workflows/ci.yml`, triggered on push
  and pull request:
  1. `build-test`: setup .NET from `global.json` → `dotnet restore --locked-mode` →
     `dotnet format --verify-no-changes` → `dotnet build -c Release` (warnings as errors) →
     `dotnet test` with coverage (Docker is available on `ubuntu-latest` for Testcontainers) →
     ReportGenerator → threshold check → upload coverage artifact →
     `dotnet ef migrations has-pending-model-changes`.
  2. `security`: NuGet audit is part of restore (`NuGetAuditMode=all`, `NuGetAuditLevel=high`;
     with warnings as errors, NU1903/NU1904 fail the build) and an explicit
     `dotnet list package --vulnerable --include-transitive --format json` step fails on
     High/Critical. Secret scan with the gitleaks CLI container over the full history (the
     gitleaks GitHub Action needs a paid licence for organisation repositories; the CLI is MIT).
  3. `image` (`needs: [build-test, security]`): `docker build` of the multi-stage `Dockerfile`
     (SDK 10 build stage → `mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled` pinned by digest,
     non-root `app` user by default), tagged `acme-ticketing-api:${{ github.sha }}`. Then a check
     that `docker inspect` reports a non-root user. Pushing to a registry is out of scope until a
     deployed environment exists (Phase 3).
  Dependabot (weekly, NuGet + GitHub Actions + Docker) supports `SEC-08`.
- **Alternatives considered**: Alpine base (chiseled is smaller, has no shell or package manager,
  and is non-root by default).

## R21. Cancellation and shutdown (`OBS-06`)

- **Decision**: `.editorconfig` sets `dotnet_diagnostic.CA2016.severity = error`. Every async
  method takes and forwards `CancellationToken`. `HostOptions.ShutdownTimeout` = 30 s, configured
  in `AddApi`.

## R22. Phase 2 seams (constitution "design for it now")

- **Decision**: No Phase 2 code in 001. The seams are structural: Application holds only
  abstractions (`Abstractions/` folder: `ITenantContext`, `ICurrentUser`, `ICorrelationContext`,
  repositories), and Infrastructure registers implementations in `AddInfrastructure`. Queue, cache,
  storage, notifications and real-time adapters will be added the same way (Application interface
  + Infrastructure implementation) without touching Events code. `ICorrelationContext` is the value
  future message publishers will forward.
