# Architecture

Acme.Ticketing's backend is one ASP.NET Core 10 Web API built with Clean Architecture. It lives in
[backend/](../backend); the frontend apps will live in `web/` from feature 008. This page
describes how the code is organised and how a request flows through it. The decisions behind it
are recorded as ADRs in [adr/](adr/README.md), and the requirements in
[backend-scaffold-checklist.md](../backend-scaffold-checklist.md).

## The whole system

```mermaid
flowchart TB
    Client["Clients<br/>organizer portal, storefront, door app (web/, feature 008+)"]
    IdP["Identity provider<br/>publishes the token signing keys"]
    Pay["Payment provider<br/>(external HTTP API)"]

    subgraph Api["Acme.Ticketing.Api (one process)"]
        direction TB
        MW["Request path, in order: correlation ID, security headers, request logging, error handling,<br/>routing, CORS, authentication, request identity, rate limiter, body limit, timeout,<br/>authorization, idempotency, controllers"]
        APP["Application: use cases, jobs, interfaces"]
        DOM["Domain: entities and rules"]
        INF["Infrastructure: EF Core, payment client, job hosting"]
        JOBS["In-process jobs: order-expiry, payment-settlement, idempotency-purge<br/>(one database lease per job)"]
        MW --> APP --> DOM
        INF --> APP
        INF --> DOM
        JOBS --> APP
        INF --- JOBS
    end

    DB[("PostgreSQL<br/>data, audit_records, check_ins,<br/>job_leases, idempotency")]

    Q["Broker (INT-02)<br/>RabbitMQ or in-process Memory, feature 012"]
    C["Read cache (INT-04)<br/>memory + Redis, feature 011"]
    S["Object storage (INT-05)<br/>S3-compatible, not built"]
    N["Notification providers (INT-06)<br/>SMTP and SNS, feature 012"]
    R["Live clients (INT-07)<br/>SignalR hub + Redis backplane, feature 012"]

    Client -->|"/api/v1, bearer token"| MW
    Client <-->|"/api/v1/live"| R
    IdP -.->|"token validation keys"| MW
    INF --> DB
    INF -->|"IPaymentGateway"| Pay
    INF --> Q
    INF --> C
    INF -.-> S
    INF --> N
    INF --> R

    classDef later stroke-dasharray:5 5,fill:none
    class S later
```

Solid arrows exist. The dashed box (object storage) is the one Phase 2 seam still not built; [integrations.md](integrations.md)
lists the interface, provider folder and emulator for each. The jobs run in the API process and
coordinate through the database, so several copies of the service do not run a job twice. Events, notifications and live
updates are off until switched on; the section "Events, notifications and live updates" shows their three paths.

## Layers and dependency direction

```mermaid
flowchart LR
    Api["Acme.Ticketing.Api<br/>controllers, request DTOs + validators,<br/>middleware, security, observability"]
    App["Acme.Ticketing.Application<br/>EventService, VenueService, TicketTypeService, OrderService,<br/>OrderSettlement, CheckInService, AuditRecordService, jobs,<br/>identity holders, roles + permissions, abstractions"]
    Dom["Acme.Ticketing.Domain<br/>Event (root of its TicketTypes), Venue, Organizer, Order,<br/>CheckIn, AuditRecord and their rules; ISO reference tables;<br/>Entity, ITenantOwned, ISoftDeletable, IAuditable"]
    Inf["Acme.Ticketing.Infrastructure<br/>EF Core + PostgreSQL, migrations, row locks, interceptors,<br/>organizer directory, payment gateways, idempotency store,<br/>job hosting + lease store, NodaTime time zones, seeding"]

    Api --> App --> Dom
    Inf --> App
    Inf --> Dom
    Api -. "Program.cs only:<br/>AddInfrastructure()" .-> Inf
```

- **Domain** has no framework or database references. `Event.Create` and `event.Update` are the only
  way to create or change an event, and they enforce its rules (title, description, start, end, venue
  capacity, sales periods). `Event` is the aggregate root of its ticket types: `AddTicketType`,
  `UpdateTicketType` and `RemoveTicketType` are the only way to change them and enforce every rule that
  spans them. `Venue.Create` / `venue.Update` enforce the venue rules. `CountryCodes` and `CurrencyCodes`
  are the ISO tables those rules use ([0016](adr/0016-reference-data-and-money.md)). `Organizer` (the
  tenant) and the append-only `AuditRecord` are created only through their factories.
- **Application** holds use cases (`EventService`, `VenueService`, `TicketTypeService`, `AuditRecordService`,
  `OrderService`, `OrderSettlement`, `CheckInService`, `CheckInQueryService`), the jobs (`Application/Jobs`), the identity
  model (`Permissions`, `Roles`, `RolePermissions`, and the scoped `TenantContext` / `CurrentUser` holders) and the interfaces
  Infrastructure implements: `IRepository<T>`, `IEventRepository`, `IVenueRepository`, `ITicketTypeRepository`,
  `IOrderRepository`, `ICheckInRepository`, `IAuditRecordReader`, `IOrganizerDirectory`, `IUnitOfWork`, `ITimeZoneCatalog`,
  `ITenantContext`, `ICurrentUser`, `ICorrelationContext`, `IPaymentGateway`, `IIdempotencyStore`, `IJobLeaseStore`,
  `IJobWorkSource`.
- **Infrastructure** implements them with EF Core and PostgreSQL. Provider-specific code (Npgsql,
  PostgreSQL error codes, row-lock SQL, generated columns, Npgsql tracing) lives only here, and so does
  NodaTime, whose embedded IANA database backs `ITimeZoneCatalog`.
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
    AZ[Authorization<br/>401 no user; 403 missing permission or inactive organizer] --> ID
    ID[IdempotencyMiddleware<br/>Idempotency-Key on place, pay, refund and check-in] --> M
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
  `{ "data": ..., "meta": { ... } }`. A `PagedResult<T>` puts paging in `meta`, plus its `Extra` values
  (the ticket type list adds `ticketsOffered`).
- Errors: every 4xx/5xx is `application/problem+json` with `traceId` and `correlationId`, whoever
  produces it (`GlobalExceptionHandler`, `[ApiController]`, model binding, the validation filter,
  status code pages). Exceptions map as: domain or request validation → 400, `NotFoundException` →
  404, `ConflictException` and the domain's `DomainConflictException` (a ticket type name already
  used in its event) → 409, oversize body → 413, anything else → 500 with no details outside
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
- Each operation names one permission (`events:read`, `events:write`, `audit:read`, `venues:read`,
  `venues:write`, `ticket-types:read`, `ticket-types:write`, `orders:read`, `orders:buy`, `orders:refund`,
  `check-ins:read`, `check-ins:write`) with
  `[Authorize(Policy = ...)]`; the policy also requires the organizer to be on the `organizers` list and
  active. The role table exists only in `RolePermissions` ([0012](adr/0012-tenant-from-claims-permission-policies-organizers.md)).
- **Work outside a request** (the development seeder and the background jobs of feature 005) creates a scope per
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

## Venues, ticket types and the capacity write path

Venues (`/api/v1/venues`) are a top-level resource; ticket types are nested under their event
(`/api/v1/events/{eventId}/ticket-types`) and are reached only through it, so an event that is unknown,
deleted or another organizer's gives 404 for every ticket type operation. An event may have a venue
(`venueId`); the event response shows it as `venue: { id, name }`.

The rule "an event's ticket types offer no more tickets than its venue holds" spans many rows, so each
write that can affect it runs in one transaction (`IUnitOfWork.ExecuteInTransactionAsync`), takes row
locks in a fixed order, and only then loads and checks the state
([0015](adr/0015-capacity-row-locks.md)):

| Operation | Locks, in order |
|---|---|
| Ticket type create / update / delete | event `FOR UPDATE` → its venue `FOR SHARE` (if any) |
| Event update | event `FOR UPDATE` → new venue `FOR SHARE` (if any) |
| Event create with a venue | venue `FOR SHARE` |
| Venue update, venue delete | venue `FOR UPDATE` (events are only read) |
| Event delete (soft) | unchanged: versioned `UPDATE` |

```mermaid
sequenceDiagram
    participant S as TicketTypeService
    participant R as Repositories
    participant E as Event aggregate
    participant D as PostgreSQL
    S->>D: BEGIN (read committed)
    S->>R: events.LockAsync(eventId)
    R->>D: SELECT venue_id … FOR UPDATE (tenant_id, is_deleted named)
    S->>R: venues.LockAsync(venueId, shared)
    R->>D: SELECT 1 … FOR SHARE
    S->>R: events.GetForChangeAsync (event + venue + ticket types, tracked)
    S->>E: AddTicketType / UpdateTicketType / RemoveTicketType (rules #1–#7)
    S->>D: SaveChanges: ticket type row + its audit record
    S->>D: COMMIT (locks released)
```

- The lock SQL is raw, so it names `tenant_id` (and `is_deleted = false` for events) itself; it returns
  only existence and the event's venue ID, and a foreign or deleted row takes no lock. Everything loaded
  afterwards goes through the normal filters. The repositories refuse to lock outside a transaction.
- A writer that waited on a lock re-reads the state and gets the same 400 capacity error it would get
  without the race, never 409; the body `version` still decides 409 for stale edits.
- Ticket type changes leave the event entry unchanged, so the event's version and stamps never move.
  `EventRepository.Update` marks only the event's own entry modified (`DbSet.Update` would also mark the
  loaded venue and ticket types and write false audit records), and a ticket type update marks only that
  ticket type, so an update that changes nothing still gets a new version and an audit record.
- Names are unique ignoring case through a stored generated `normalized_name` column with a unique index;
  the unit of work maps a violation of either index to the same 409 detail as the check before it.
- Prices are exact decimals normalized to the currency's minor units and stored as unconstrained
  `numeric`, so `"25.00"` → `"30.00"` reads the same in the API, the database and audit records.

## Orders, payments and idempotency (feature 004)

Attendees (role `attendee`, same identity provider) place, pay, cancel and read their own orders under
`/api/v1/me/orders`; organizer users read orders under `/api/v1/orders` and administrators refund them. `Order` is one
aggregate (lines, payment attempts, tickets) in Domain that owns every status rule; "expired" is computed from time, never
by a timer ([0018](adr/0018-order-holds-and-availability.md)). Orders write audit records through
`IRecordsAuditEvents` entries drained by the existing interceptor in the same save.

The lock order of ADR 0015 gains two steps: **event** (`FOR SHARE` for purchases and payment starts, `FOR UPDATE` for 003 writes
and event delete) → **venue** → **ticket types** (`FOR UPDATE`, purchases only, in ID order) → **order** (`FOR UPDATE`).
Placing locks the event and the ordered ticket types, then counts sold and held from order rows in one grouped query.

A payment (and a refund) runs in three steps, with no transaction open during the provider call
([0019](adr/0019-payment-gateway-and-unknown-outcomes.md)):

```mermaid
sequenceDiagram
    participant C as Client
    participant M as IdempotencyMiddleware
    participant S as OrderService
    participant D as PostgreSQL
    participant P as IPaymentGateway
    C->>M: POST …/pay (Idempotency-Key)
    M->>D: claim key (own commit)
    M->>S: PayAsync
    S->>D: [txn 1] event FOR SHARE, order FOR UPDATE, add pending charge, commit
    S->>P: ChargeAsync (provider key = attempt ID)
    P-->>S: succeeded / declined / rejected / unavailable
    S->>D: [txn 2] order FOR UPDATE, complete / decline / reject / mark unknown, commit
    S-->>M: response (or exception → central handler)
    M->>D: store response (2xx, 4xx except 409) or release key
    M-->>C: response
```

`IdempotencyMiddleware` sits right after `UseAuthorization()`, so 401, 403 and 429 never use a key
([0017](adr/0017-idempotency-keys.md)). An unknown payment outcome keeps the tickets held for a grace period, and the next
access resolves it by a lookup with the attempt's own provider key; a charge confirmed after the grace period is refunded
automatically. `PaymentProviderHealthCheck` reports `Degraded` while the payment client's circuit is open.

Phase 2 seams: `IIdempotencyStore` (a Redis store), `IOrderRepository.GetTicketCountsAsync` (a cached decorator with tenant-scoped
keys), and the points where an `IOrderNotifier` would be called when an order is paid or refunded. Feature 005's worker calls the
same `ResolvePendingPaymentAsync` for orders nobody opens.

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

## Background jobs (feature 005)

Three jobs (`order-expiry`, `payment-settlement`, `idempotency-purge`) run inside the API process. The job logic is
plain Application code (`Application/Jobs`); one `JobHostedService` per job (Infrastructure) owns its schedule
([0020](adr/0020-in-process-jobs-with-database-lease.md)). The jobs settle orders through `IOrderSettlement`, the same code the
request paths use ([0021](adr/0021-shared-settlement-and-item-backoff.md)).

```text
JobHostedService (one per job)
  wait for ApplicationStarted
  loop:
    IJobLeaseStore.TryAcquire(job)  ── Held / NotDue ──► sleep (bounded by the interval) ──┐
        │ Acquired                                                                         │
        ▼                                                                                  │
    run (own DI scope, CorrelationId = run id), retry with growing waits keeping the lease │
        IJobWorkSource.Find…(batch)         ids only, tenant filter ignored                │
        for each item:  renew lease → tenant scope (order's tenant, actor system)          │
                        IOrderSettlement.Resolve… / ExpireAsync → Changed | NothingToDo    │
                        | ProviderUnreachable | exception → job_item_failures backoff      │
    IJobLeaseStore.Release(result, next_due_at = end of run + interval)  ──────────────────┘
  on stop: abort between items, release under its own 5 s token with next_due_at = now
```

- `job_leases` (one row per job: holder, lease expiry, next due, last result, consecutive failures) and `job_item_failures`
  are the only new tables; every time in them is the database clock.
- `IJobWorkSource` is the **queue seam** (`INT-02`): a later version can publish one message per order instead of returning
  IDs, and the job body stays the same. `IJobLeaseStore` is the **cache seam** (`INT-04`): a Redis-backed store can replace the
  table without touching a job.
- Logs, metrics (meter `Acme.Ticketing.Jobs`) and alerts are described in
  [operations/jobs.md](operations/jobs.md). Jobs have no health check.

## Check-in (feature 006)

Door staff admit a ticket once. The module is `CheckIns` in Domain (`CheckIn`, `TicketCodeFormat`, the refusal exceptions),
Application (`CheckInService`, `CheckInQueryService`, `ICheckInRepository`, `CursorPage<T>`) and Infrastructure
(`CheckInRepository`, `CheckInConfiguration`, `CheckInEvents`). "Checked in" is derived from `check_ins.ticket_id`; `tickets` and
`orders` are never written ([0022](adr/0022-check-in-as-append-only-record.md)).

```text
POST /events/{eventId}/check-ins   (401 → 429 → 403 → Idempotency-Key → 400 → service)
  CheckInService.AdmitAsync
    1. normalize the code (Crockford Base32, 26 chars)            → 404 ticket-code-not-recognized
    2. find the ticket through the tenant filter                  → 404 ticket-code-not-recognized (same bytes)
    3. find the event (soft-deleted included), check the period   → 422 check-in-not-open
    4. the ticket's event must be the route's event               → 422 ticket-for-different-event
    5. ExecuteInTransactionAsync:
         SELECT 1 FROM tickets WHERE id AND tenant_id FOR UPDATE   (the only lock; no order lock)
         check-in exists?  → 422 ticket-already-checked-in (with the first one's time, gate, staff)
         ticket void?      → 422 ticket-void
         CheckIn.Record + audit entry check-in.admitted, one SaveChanges, commit      → 201
```

- **Lock order** is event (read, no lock) then ticket, so a check-in never waits for a purchase, and a refund and a check-in of the
  same ticket meet on the ticket row only. `ux_check_ins_ticket_id` and the `check_ins_append_only` trigger are the backstops.
- **Refusals** are 404 and 422, never 409, so the `Idempotency-Key` middleware stores and replays them
  ([0023](adr/0023-cursor-paging-and-refusal-statuses.md)). Application has no logging package: refusals go to the `ICheckInEvents`
  port (Infrastructure writes the log, with the four-character code prefix only) and to the `Acme.Ticketing.CheckIns` meter
  (`checkins`, tag `result`).
- **Reads**: the list is the first **cursor** page (`CursorPage<T>`, keyset `(checked_in_at, id) DESC`); attendance is one grouped
  statement, so issued, checked in and not yet always agree; the lookup is a `POST` so the code stays out of URLs.
- **Policies**: `check-ins:write` and `check-ins:read` are permissions; `check-ins:lookup` is an any-of policy (a requirement and
  handler) and not in `Permissions.All`. The `check-in` rate limit (120 per 60 s per user) covers the action only.
- **Seams for Phase 2**: a check-in notifier (`INT-06`, `INT-07`) would be called from the one place after the commit in
  `CheckInService`; the attendance summary can be served from a cache (`INT-04`) because it is one read-only query with a tenant
  scoped key.

## Events, notifications and live updates (feature 012)

One write path feeds three: the event outbox, the notification path and the live path. Each is off unless switched on (`Messaging`, `Notifications`, `Live`); with all off the service behaves as before.

```mermaid
flowchart LR
    subgraph Path1["Path 1: events"]
        direction TB
        REQ["Request or job<br/>(purchase, pay, refund, check-in, event change)"]
        ENT["Entities raise domain events<br/>(Order, CheckIn, Event, TicketType)"]
        TX[("PostgreSQL, one transaction:<br/>the change + outbox_messages row")]
        REL["OutboxRelayService<br/>(every copy; claim, confirm)"]
        BRK["Broker<br/>acme.events exchange"]
        REQ --> ENT --> TX --> REL --> BRK
    end

    subgraph Path2["Path 2: notifications"]
        direction TB
        QN["queue acme.q.notifications"] --> CN["NotificationConsumer<br/>plans rows in notification_messages<br/>(+ consumed_messages, same transaction)"]
        CN --> DISP["NotificationDispatchService<br/>claim, template, send, retry<br/>per-channel breaker"]
        DISP --> PRV["SMTP / SNS<br/>(Mailpit locally)"]
    end

    subgraph Path3["Path 3: live updates"]
        direction TB
        QL["queue acme.q.live-updates"] --> CL["LiveUpdateConsumer<br/>reads current figures, coalesces"]
        CL --> HUB["SignalR groups t:tenant:kind<br/>(Redis backplane across copies)"]
        HUB --> SCR["Organizer and door screens"]
    end

    BRK --> QN
    BRK --> QL
    OPS["ticketing-ops<br/>(dead events: list, replay, remove)"] -.->|"database only"| TX
```

- **Path 1** guarantees an event exists if and only if its change committed (same transaction), and is delivered at least once. [ADR 0026](adr/0026-domain-events-through-an-entity-raised-outbox.md).
- **Path 2** never sends from the request, plans before it sends, and does not spend retries during a provider outage. [ADR 0027](adr/0027-notifications-plan-then-dispatch-with-an-outage-safe-retry-rule.md).
- **Path 3** is push-only and best effort; a client reloads on `connected` and `resync`. Groups are built only by `LiveKinds`. [ADR 0028](adr/0028-live-updates-signalr-groups-by-update-kind-and-a-redis-backplane.md), [live-updates.md](live-updates.md).
- **Operators** handle dead events with `ticketing-ops`, which touches only the database; the running service republishes a replay. [ADR 0029](adr/0029-an-operations-tool-for-dead-events.md), [operations/messaging.md](operations/messaging.md).
- The consumer runner is the one place every consumer gets its tenant scope: the envelope names a tenant and the database row confirms it (`FR-1207`). The architecture tests that keep the layers clean are listed in
  [integrations.md](integrations.md#checks-that-keep-the-rule-true).

## Phase 2 seams

The Phase 2 items still open are object storage and service-to-service auth; the queue, cache, notifications and real-time items were promoted and built in features 011 and 012. Each is added the same way the database and the payment gateway were: an interface in
`Application/Abstractions`, an implementation in Infrastructure registered in `AddInfrastructure`,
with no change to Domain or to existing use cases. [integrations.md](integrations.md) has the table of
the integrations (interface, provider folder, emulator, tenant rule, what stays unchanged).
`ICorrelationContext` is the value message publishers will forward. The seams left by features 002 to 006:

- **Cache (`INT-04`)**: built in feature 011 for venues, events and ticket types as decorators of the
  application services ([ADR 0024](adr/0024-read-cache-as-service-decorators-with-scope-tokens.md),
  [ADR 0025](adr/0025-failure-and-recovery-of-the-read-cache.md)): tenant-first keys, invalidation by replacing a
  scope token, compare-and-store, live ticket counts, a database epoch for recovery. Still open: a cached
  decorator of `IOrganizerDirectory` (invalidated on suspension to keep "next request" semantics) and the rate
  limiter's partition key function, for a shared Redis-backed limiter instead of per-instance counters.
- **Object storage (`INT-05`)**: `Venue` can gain an image reference without changing existing fields.
- **Service-to-service auth (`SEC-03`)**: permission policies don't care where a permission comes from,
  so a handler that maps client-credentials scopes to the same `Permissions` sits next to
  `PermissionHandler`.
- **Audited actions that are not CRUD** (refunds): an Application `IAuditTrail.Record(...)` that adds an
  `AuditRecord.Create(...)` to the current unit of work. Price changes need none: they are
  `ticket-type.updated` records with the old and new price.

## Key decisions

Each decision is an ADR in [adr/](adr/README.md).

| ADR | Decision | Why |
|---|---|---|
| [0001](adr/0001-clean-architecture-and-composition-roots.md) | Clean Architecture, one composition root per layer | Dependencies point inward and tests can enforce it |
| [0002](adr/0002-controllers-over-minimal-apis.md) | Controllers, not minimal APIs | Per-version OpenAPI, the `data + meta` envelope and ProblemDetails apply to every endpoint from one place |
| [0003](adr/0003-service-per-resource-without-mediator.md) | One service per resource, no mediator | The request → command → entity → response flow is explicit and easy to unit test |
| [0004](adr/0004-body-version-optimistic-concurrency.md) | Version in the request body | A stale edit gets 409 and nothing is lost |
| [0005](adr/0005-named-query-filters-for-tenant-and-soft-delete.md) | Named query filters for tenant and soft delete | Every query is scoped, and a reviewed case can drop one filter |
| [0006](adr/0006-database-provider-switch-and-migrations.md) | One database provider switch, EF Core migrations | The provider is one setting and schema changes are versioned |
| [0007](adr/0007-strict-utc-timestamps.md) | Strict UTC timestamps | No ambiguity about time zones in input or output |
| [0008](adr/0008-swashbuckle-with-asp-versioning.md) | Swashbuckle with Asp.Versioning | Versioned API documents from the code |
| [0009](adr/0009-test-stack-shouldly-archunitnet-respawn.md) | xUnit v3, Shouldly, NSubstitute, Testcontainers, Respawn, ArchUnitNET | Real PostgreSQL in tests and architecture rules as tests |
| [0010](adr/0010-chiseled-image-and-gitleaks-cli.md) | Chiseled non-root image, gitleaks CLI | Small attack surface and a secret scan of the full history |
| [0011](adr/0011-jwt-bearer-from-settings-and-local-tokens.md) | JWT bearer from settings, local tokens from `dotnet user-jwts` | Same validation code locally and deployed |
| [0012](adr/0012-tenant-from-claims-permission-policies-organizers.md) | Tenant from claims, permission policies, organizer list | The client cannot choose its tenant |
| [0013](adr/0013-audit-trail-interceptor-and-append-only-triggers.md) | Audit by SaveChanges interceptor, append-only triggers | The record is written in the same transaction and cannot be edited |
| [0014](adr/0014-rate-limiting-and-cors.md) | Built-in rate limiting, allow-list CORS | Per-user limits and no browser origin by default |
| [0015](adr/0015-capacity-row-locks.md) | Row locks in a fixed order | The venue capacity rule holds under concurrency without deadlocks |
| [0016](adr/0016-reference-data-and-money.md) | Reference data in code, embedded time zones, exact prices | The image has no OS time zone data and money needs exact decimals |
| [0017](adr/0017-idempotency-keys.md) | Idempotency keys as middleware over a committed claim row | A retried purchase never repeats |
| [0018](adr/0018-order-holds-and-availability.md) | Order holds, computed availability, extended lock order | Overselling is impossible and no timer is needed for expiry |
| [0019](adr/0019-payment-gateway-and-unknown-outcomes.md) | Payment gateway, unknown outcomes | A customer is never charged twice |
| [0020](adr/0020-in-process-jobs-with-database-lease.md) | In-process jobs with a database lease | Several copies do not run a job twice, with no extra infrastructure |
| [0021](adr/0021-shared-settlement-and-item-backoff.md) | One settlement path, item backoff, skew-tolerant clock | Requests and jobs behave the same and a bad item cannot block the rest |
| [0022](adr/0022-check-in-as-append-only-record.md) | Check-in as an append-only record, derived state | One valid scan admits a ticket and history is never rewritten |
| [0023](adr/0023-cursor-paging-and-refusal-statuses.md) | Cursor paging, refusals as 404 and 422, lookups as POST | Replays of a refusal are identical and codes stay out of URLs |
| [0024](adr/0024-read-cache-as-service-decorators-with-scope-tokens.md) | Read cache as service decorators with scope tokens | A cached answer is never older than an acknowledged write, and the cache can be off |
| [0025](adr/0025-failure-and-recovery-of-the-read-cache.md) | Failure and recovery of the read cache | A slow or dead Redis changes no answer, and recovery needs no operator |
| [0026](adr/0026-domain-events-through-an-entity-raised-outbox.md) | Domain events through an entity-raised outbox | A change and its event commit together, and a broker outage loses nothing |
| [0027](adr/0027-notifications-plan-then-dispatch-with-an-outage-safe-retry-rule.md) | Notifications: plan, then dispatch, with an outage-safe retry rule | A provider outage never slows a purchase or burns retries, and a message is planned once |
| [0028](adr/0028-live-updates-signalr-groups-by-update-kind-and-a-redis-backplane.md) | Live updates: SignalR groups by update kind and a Redis backplane | One organizer's screen never receives another's data, and a push crosses copies |
| [0029](adr/0029-an-operations-tool-for-dead-events.md) | An operations tool for dead events | Operators can list and replay failures with no new endpoint and no broker credentials |

## Delivery

- CI ([ci.yml](../.github/workflows/ci.yml)): `build-test` (locked restore, format, 0-warning build,
  tests with an 80 % Domain + Application line-coverage gate, pending-model check, migration bundle)
  `cache-tests` and `messaging-tests` (the whole integration suite again with the cache on or unreachable, and with events on in memory, on RabbitMQ or unreachable), and
  `security` (vulnerable packages, gitleaks over full history, the messaging secrets absent from committed files) run in parallel; `image` runs only
  when all pass and checks that `ticketing-ops` and the templates are in the image.
- Image ([Dockerfile](../backend/Dockerfile)): multi-stage, chiseled ASP.NET Core runtime pinned by digest,
  non-root `app` user, no secrets.
- Migrations are applied at startup only in Development; deployments run the migration bundle.
