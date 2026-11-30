# Architecture

Acme.Ticketing's backend is one ASP.NET Core 10 Web API built with Clean Architecture. It lives in
[backend/](../backend); the frontend apps will live in `web/` from feature 008. This page
describes how the code is organised and how a request flows through it. The decisions behind it
are recorded as ADRs in [adr/](adr/README.md), and the requirements in
[backend-scaffold-checklist.md](../backend-scaffold-checklist.md).

## Layers and dependency direction

```mermaid
flowchart LR
    Api["Acme.Ticketing.Api<br/>controllers, request DTOs + validators,<br/>middleware, security, observability"]
    App["Acme.Ticketing.Application<br/>EventService, AuditRecordService,<br/>identity holders, roles + permissions,<br/>repository and context abstractions"]
    Dom["Acme.Ticketing.Domain<br/>Event, Organizer, AuditRecord and their rules,<br/>Entity, ITenantOwned, ISoftDeletable, IAuditable"]
    Inf["Acme.Ticketing.Infrastructure<br/>EF Core + PostgreSQL, migrations,<br/>interceptors, organizer directory, seeding"]

    Api --> App --> Dom
    Inf --> App
    Inf --> Dom
    Api -. "Program.cs only:<br/>AddInfrastructure()" .-> Inf
```

- **Domain** has no framework or database references. `Event.Create` and `event.Update` are the only
  way to create or change an event, and they enforce its rules (title, description, start, end).
  `Organizer` (the tenant) and the append-only `AuditRecord` are created only through their factories.
- **Application** holds use cases (`EventService`, `AuditRecordService`), the identity model
  (`Permissions`, `Roles`, `RolePermissions`, and the scoped `TenantContext` / `CurrentUser` holders) and
  the interfaces Infrastructure implements: `IRepository<T>`, `IEventRepository`, `IAuditRecordReader`,
  `IOrganizerDirectory`, `IUnitOfWork`, `ITenantContext`, `ICurrentUser`, `ICorrelationContext`.
- **Infrastructure** implements them with EF Core and PostgreSQL. Provider-specific code (Npgsql,
  PostgreSQL error codes, Npgsql tracing) lives only here.
- **Api** is the HTTP boundary: request DTOs and FluentValidation validators, Mapperly mapping to
  commands, controllers, middleware, logging, tracing, health and OpenAPI, and everything HTTP-specific
  about security in `Security/`: JWT bearer, the request-identity middleware, permission and
  active-organizer policies, the rate limiter and CORS.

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
    J[Routing] --> CO
    CO[CORS<br/>answers preflights; headers only for Cors:AllowedOrigins] --> AN
    AN[Authentication<br/>JWT bearer; a bad token leaves the user anonymous] --> RI
    RI[RequestIdentityMiddleware<br/>claims → CurrentUser, TenantContext] --> RL
    RL[Rate limiter<br/>user:&lt;sub&gt; or ip:&lt;address&gt;; 429 + Retry-After] --> K
    K[RequestBodyLimitMiddleware<br/>413 over the limit; endpoint override] --> L
    L[Request timeouts<br/>504 after RequestLimits:TimeoutSeconds] --> AZ
    AZ[Authorization<br/>401 no user; 403 missing permission or inactive organizer] --> M
    M[Controllers:<br/>allowed-query filter → model binding → validation filter → action → envelope filter]
```

Body-limit and timeout middleware run after routing so `[RequestSizeLimit]` and `[RequestTimeout]` on
an endpoint override the defaults. The security steps are ordered so that (FR-112, research R27, R32,
R33):

- CORS answers a preflight from any origin before anything can refuse, count or log it;
- authentication runs before the limiter, so valid users get their own partition while rejected
  tokens are counted under their address;
- the limiter runs before authorization, so anonymous floods are cut before 401 work and before the
  organizer lookup;
- authorization runs before MVC, so a refusal (401/403) comes before model binding, validation and
  data access, and another organizer's item is then a 404 from the tenant filter.

`/health/live` and `/health/ready` are `AllowAnonymous` and `DisableRateLimiting`.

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

## Identity, tenancy and soft delete

```mermaid
flowchart LR
    Tok[Validated JWT<br/>sub, name, tenant_id, role] --> RI[RequestIdentityMiddleware]
    RI --> CU[CurrentUser<br/>actor id + display name]
    RI --> TC[TenantContext<br/>exactly one GUID, else unset]
    TC --> AO[ActiveOrganizerHandler<br/>organizers row must be Active]
    Tok --> PH[PermissionHandler<br/>RolePermissions.For roles]
    TC --> F1["Named query filter 'Tenant'<br/>TenantId == current tenant"]
    TC --> I1[TenantStampingInterceptor<br/>stamps TenantId on insert,<br/>never changes it]
    F2["Named query filter 'SoftDelete'<br/>!IsDeleted"]
    F1 & F2 --> Q[Every EF Core query]
```

- The organizer comes only from the validated `tenant_id` claim; headers, query, route and body are
  never read. Reading `TenantId` before it is set throws, so a query never runs unscoped.
- Each operation names one permission (`events:read`, `events:write`, `audit:read`) with
  `[Authorize(Policy = ...)]`; the policy also requires the organizer to be on the `organizers` list and
  active. The role table exists only in `RolePermissions` ([0012](adr/0012-tenant-from-claims-permission-policies-organizers.md)).
- **Work outside a request** (the development seeder now, background workers in 005) creates a scope per
  organizer and calls `TenantContext.Use(organizerId)` before touching data; the actor stays `system`
  unless it calls `CurrentUser.Use`, and the correlation ID is a generated UUID v7.

- Every `ITenantOwned` entity gets the `Tenant` filter and every `ISoftDeletable` entity the
  `SoftDelete` filter ([TicketingDbContext.cs](../backend/src/Acme.Ticketing.Infrastructure/Persistence/TicketingDbContext.cs)).
  They are named, so a reviewed case can switch off one without the other.
- The tenant never comes from the request. Another organizer's event, a deleted event and an unknown
  ID all return 404.
- Delete marks the entity for removal; `SoftDeleteInterceptor` turns that into an update that sets
  `IsDeleted`, `DeletedAt` and `DeletedBy`. Interceptors run in this order: audit trail → soft delete →
  tenant stamping → version and actor stamps.

## Audit trail write path

```mermaid
sequenceDiagram
    participant S as EventService
    participant U as UnitOfWork / DbContext
    participant A as AuditTrailInterceptor
    participant O as Soft delete, tenant, version interceptors
    participant D as PostgreSQL
    S->>U: Add / Update / Remove(event)
    S->>U: SaveChangesAsync
    U->>A: SavingChanges
    A->>U: add AuditRecord (event.created / updated + changes / deleted)
    U->>O: SavingChanges (stamp tenant, version, actor on both)
    U->>D: one transaction: the change + its audit row
    D-->>U: commit, or roll back both
```

- Every `IAuditable` entity gets one record per create, update and delete, with the actor from
  `CurrentUser`, the time from `TimeProvider` and the request's correlation ID. Refused requests never
  reach `SaveChanges`, so they write nothing; a lost race rolls back its record with its change
  ([0013](adr/0013-audit-trail-interceptor-and-append-only-triggers.md)).
- `audit_records` is append-only: the interceptor refuses a tracked update or delete, and PostgreSQL
  triggers refuse `UPDATE`, `DELETE` and `TRUNCATE` for every role. Organizer administrators read it
  through `GET /api/v1/audit-records` (`audit:read`).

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
publishers will forward. Feature 002 leaves three more seams:

- **Cache (`INT-04`)**: a cached decorator of `IOrganizerDirectory`, invalidated on suspension so it
  keeps "next request" semantics; the rate limiter's partition key function, for a shared Redis-backed
  limiter instead of per-instance counters.
- **Service-to-service auth (`SEC-03`)**: permission policies don't care where a permission comes from,
  so a handler that maps client-credentials scopes to the same `Permissions` sits next to
  `PermissionHandler`.
- **Audited actions that are not CRUD** (refunds, price changes): an Application `IAuditTrail.Record(...)`
  that adds an `AuditRecord.Create(...)` to the current unit of work.

## Delivery

- CI ([ci.yml](../.github/workflows/ci.yml)): `build-test` (locked restore, format, 0-warning build,
  tests with an 80 % Domain + Application line-coverage gate, pending-model check, migration bundle)
  and `security` (vulnerable packages, gitleaks over full history) run in parallel; `image` runs only
  when both pass.
- Image ([Dockerfile](../backend/Dockerfile)): multi-stage, chiseled ASP.NET Core runtime pinned by digest,
  non-root `app` user, no secrets.
- Migrations are applied at startup only in Development; deployments run the migration bundle.
