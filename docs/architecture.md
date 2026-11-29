# Architecture

Acme.Ticketing's backend is one ASP.NET Core 10 Web API built with Clean Architecture. It lives in
[backend/](../backend); the frontend apps will live in `web/` from feature 008. This page
describes how the code is organised and how a request flows through it. The decisions behind it
are recorded as ADRs in [adr/](adr/README.md), and the requirements in
[backend-scaffold-checklist.md](../backend-scaffold-checklist.md).

## Layers and dependency direction

```mermaid
flowchart LR
    Api["Acme.Ticketing.Api<br/>controllers, request DTOs + validators,<br/>middleware, observability"]
    App["Acme.Ticketing.Application<br/>EventService, commands, responses,<br/>repository and context abstractions"]
    Dom["Acme.Ticketing.Domain<br/>Event and its rules,<br/>Entity, ITenantOwned, ISoftDeletable"]
    Inf["Acme.Ticketing.Infrastructure<br/>EF Core + PostgreSQL, migrations,<br/>interceptors, tenancy, seeding"]

    Api --> App --> Dom
    Inf --> App
    Inf --> Dom
    Api -. "Program.cs only:<br/>AddInfrastructure()" .-> Inf
```

- **Domain** has no framework or database references. `Event.Create` and `event.Update` are the only
  way to create or change an event, and they enforce its rules (title, description, start, end).
- **Application** holds use cases (`EventService`) and the interfaces Infrastructure implements:
  `IRepository<T>`, `IEventRepository`, `IUnitOfWork`, `ITenantContext`, `ICurrentUser`,
  `ICorrelationContext`.
- **Infrastructure** implements them with EF Core and PostgreSQL. Provider-specific code (Npgsql,
  PostgreSQL error codes, Npgsql tracing) lives only here.
- **Api** is the HTTP boundary: request DTOs and FluentValidation validators, Mapperly mapping to
  commands, controllers, middleware, logging, tracing, health and OpenAPI.

Each layer has one composition root: `AddApplication()`, `AddInfrastructure(configuration)`,
`AddApi()` / `UseApi()`. [Program.cs](../backend/src/Acme.Ticketing.Api/Program.cs) calls only those. The
architecture tests in [backend/tests/Acme.Ticketing.ArchitectureTests](../backend/tests/Acme.Ticketing.ArchitectureTests)
fail the build if a dependency points the wrong way or `Program.cs` does anything else.

## Request pipeline

Middleware order, set in `UseApi` ([DependencyInjection.cs](../backend/src/Acme.Ticketing.Api/DependencyInjection.cs)):

```mermaid
flowchart TD
    A[CorrelationIdMiddleware<br/>X-Correlation-ID → log context, trace, response header] --> B
    B[SecurityHeadersMiddleware<br/>nosniff; no-store on /api, set in OnStarting] --> C
    C[ForwardedHeaders<br/>only when ForwardedHeaders:Enabled] --> D
    D[Serilog request logging<br/>one Information line per request] --> E
    E[ErrorResponseLoggingMiddleware<br/>logs non-exception errors once] --> F
    F[Exception handler → GlobalExceptionHandler<br/>ProblemDetails; logs exception errors once] --> G
    G[Status code pages<br/>ProblemDetails for 404/405/504 without a body] --> H
    H[HSTS + HTTPS redirection<br/>outside Development] --> I
    I[Swagger<br/>Development or ApiDocs:Enabled] --> J
    J[Routing] --> K
    K[RequestBodyLimitMiddleware<br/>413 over the limit; endpoint override] --> L
    L[Request timeouts<br/>504 after RequestLimits:TimeoutSeconds] --> M
    M[Controllers:<br/>allowed-query filter → model binding → validation filter → action → envelope filter]
```

Body-limit and timeout middleware run after routing so `[RequestSizeLimit]` and `[RequestTimeout]` on
an endpoint override the defaults. Feature 002 adds authentication and authorization after the
timeouts.

### Responses and errors

- Success: actions return plain models; `EnvelopeResultFilter` wraps every 2xx object result as
  `{ "data": ..., "meta": { ... } }`. A `PagedResult<T>` puts paging in `meta`.
- Errors: every 4xx/5xx is `application/problem+json` with `traceId` and `correlationId`, whoever
  produces it (`GlobalExceptionHandler`, `[ApiController]`, model binding, the validation filter,
  status code pages). Exceptions map as: domain or request validation → 400, `NotFoundException` →
  404, `ConflictException` → 409, oversize body → 413, anything else → 500 with no details outside
  Development.
- Each failure is logged exactly once with its correlation ID: by `GlobalExceptionHandler` for
  exceptions, by `ErrorResponseLoggingMiddleware` for everything else. Framework events that would
  duplicate them are lowered (EF Core command errors, the timeout middleware's warning).

## Tenancy and soft delete

```mermaid
flowchart LR
    Req[Request] --> TC[ITenantContext<br/>001: Tenancy:DefaultTenantId<br/>002: token claim]
    TC --> F1["Named query filter 'Tenant'<br/>TenantId == current tenant"]
    TC --> I1[TenantStampingInterceptor<br/>stamps TenantId on insert,<br/>never changes it]
    F2["Named query filter 'SoftDelete'<br/>!IsDeleted"]
    F1 & F2 --> Q[Every EF Core query]
```

- Every `ITenantOwned` entity gets the `Tenant` filter and every `ISoftDeletable` entity the
  `SoftDelete` filter ([TicketingDbContext.cs](../backend/src/Acme.Ticketing.Infrastructure/Persistence/TicketingDbContext.cs)).
  They are named, so a reviewed case can switch off one without the other.
- The tenant never comes from the request. Another organizer's event, a deleted event and an unknown
  ID all return 404.
- Delete marks the entity for removal; `SoftDeleteInterceptor` turns that into an update that sets
  `IsDeleted`, `DeletedAt` and `DeletedBy`. Interceptors run in this order: soft delete → tenant
  stamping → audit and version.
- In feature 002 only the `ITenantContext` and `ICurrentUser` registrations change.

## Optimistic concurrency

```mermaid
sequenceDiagram
    participant C as Client
    participant S as EventService
    participant D as Database
    C->>S: PUT /events/{id} { ..., version: 1 }
    S->>D: load event (tenant + soft-delete filters)
    alt stored version ≠ 1
        S-->>C: 409 "changed by someone else"
    else versions match
        S->>S: event.Update(...) (domain rules)
        S->>S: original Version := 1
        S->>D: UPDATE ... SET version = 2 WHERE id = @id AND version = 1
        alt 0 rows (a concurrent writer won)
            D-->>S: DbUpdateConcurrencyException
            S-->>C: 409 (UnitOfWork → ConflictException)
        else 1 row
            S-->>C: 200 { version: 2 }
        end
    end
```

`Version` is a provider-neutral `bigint` concurrency token, set to 1 on insert and incremented on
every update and soft delete by `AuditVersionInterceptor`. A stale, resent or racing update always
gets 409 and changes nothing. A database constraint violation also maps to 409.

## Timestamps

All timestamps are `DateTimeOffset` in UTC, truncated to whole microseconds (PostgreSQL precision).
JSON and query-string input must carry `Z` or an explicit offset; output is always `...Z`.

## Observability

- **Logs**: Serilog, configured once ([LoggingSetup.cs](../backend/src/Acme.Ticketing.Api/Observability/LoggingSetup.cs)).
  JSON lines outside Development with `@t`, `@l`, `@m`, `CorrelationId`, `TraceId`, `Environment`,
  `Version`, `UserId`, written by a `Serilog.Expressions` template rather than the compact JSON
  formatter, because compact JSON omits `@l` for Information and every line needs a level. Sensitive property names (`Logging:Masking:PropertyNames`) are written as `***`.
  Bodies and headers are never logged.
- **Traces**: OpenTelemetry with ASP.NET Core, HttpClient and Npgsql spans in one trace. OTLP export
  only when `OpenTelemetry:OtlpEndpoint` is set; `docker compose --profile tracing up -d` starts a
  local dashboard.
- **Health**: `/health/live` (process) and `/health/ready` (database, 5 s timeout). Details only for
  `HealthChecks:InternalNetworks`.
- **Correlation**: `X-Correlation-ID` is accepted when safe, otherwise generated, and is forwarded on
  outbound `HttpClient` calls.

## Phase 2 seams

Phase 2 items (queue, cache, object storage, notifications, real-time, service-to-service auth) are not
built yet. Each will be added the same way the database was: an interface in
`Application/Abstractions`, an implementation in Infrastructure registered in `AddInfrastructure`,
with no change to Domain or to existing use cases. `ICorrelationContext` is the value message
publishers will forward.

## Delivery

- CI ([ci.yml](../.github/workflows/ci.yml)): `build-test` (locked restore, format, 0-warning build,
  tests with an 80 % Domain + Application line-coverage gate, pending-model check, migration bundle)
  and `security` (vulnerable packages, gitleaks over full history) run in parallel; `image` runs only
  when both pass.
- Image ([Dockerfile](../backend/Dockerfile)): multi-stage, chiseled ASP.NET Core runtime pinned by digest,
  non-root `app` user, no secrets.
- Migrations are applied at startup only in Development; deployments run the migration bundle.
