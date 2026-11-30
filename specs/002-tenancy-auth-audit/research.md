# Research: Multi-Tenancy, Authentication, Authorization and Audit Trail

**Feature**: 002-tenancy-auth-audit | **Date**: 2026-12-01

Every decision takes its stack from the configuration.md **Effective Answer** column, through the
constitution's Technology Stack table: `I01` pluggable JWT / OIDC, `I02` permission / policy-based,
`I04` shared database + `TenantId`, `SEC04` audit trail on, `API07.RATE` and `API07.CORS` on.
Where configuration leaves a choice open (a library, a claim name, a default), the decision and
the alternatives are recorded here. Numbering continues from feature 001 (R1–R22), so `R23` here
never collides with a 001 reference.

---

## R23. JWT bearer authentication, configured from settings (`SEC-01`, FR-101–FR-103)

- **Decision**:
  - `Microsoft.AspNetCore.Authentication.JwtBearer` with one scheme, `Bearer`, registered with
    `AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer()`. The scheme binds the
    framework's standard section `Authentication:Schemes:Bearer` (`Authority`, `ValidAudiences`,
    `ValidIssuer`, `RequireHttpsMetadata`, `SigningKeys`), so switching identity provider is a
    settings change (FR-102). Code adds only what settings can't express:
    `MapInboundClaims = false` (claim names stay as issued: `sub`, `name`, `tenant_id`), the
    `NameClaimType` / `RoleClaimType` from `Identity:Claims` (R25), `ClockSkew` from
    `Identity:ClockSkewSeconds` (default 60), and `ValidateLifetime`, `ValidateIssuer`,
    `ValidateAudience`, `ValidateIssuerSigningKey` all `true`.
  - An `OnTokenValidated` handler rejects (`context.Fail`) a token whose user-identifier claim is
    missing, empty or longer than 100 characters, the length of the `created_by` / `updated_by` /
    `deleted_by` columns. Such a request is "not authenticated" (401), because the service can't
    tell who is calling.
  - A typed, validated `JwtBearerSettings` mirror of the same section (`CB-04`) fails startup when:
    no audience is configured; outside `Development` and `Testing`, `Authority` is missing or not
    `https`, or any `SigningKeys` are present (local keys are a development-only mechanism,
    FR-105); `RequireHttpsMetadata=false` outside `Development` and `Testing`.
  - The JWT handler fetches the provider's signing keys from `Authority` lazily and caches them
    (framework default: refresh every 12 h, and on an unknown key id at most every 5 min).
    Readiness does **not** check the identity provider (spec edge case).
- **Rationale**: `I01` = pluggable JWT / OIDC, and the checklist example for `SEC-01` is exactly
  `AddJwtBearer` from settings. Using the framework's own section name means `dotnet user-jwts`
  (R24) works with no extra code.
- **Alternatives considered**: A custom `Auth:Authority` / `Auth:Audience` section copied into the
  options (duplicates the framework binding and breaks `dotnet user-jwts`). OpenIddict or Duende
  IdentityServer hosted in the service (an identity provider, not a resource server; out of scope
  by spec assumption "identity lives in the identity provider").

## R24. Local test credentials (FR-105, SC-108)

- **Decision**: `dotnet user-jwts` (ships with the .NET SDK). The README shows one command per role,
  for example:

  ```bash
  dotnet user-jwts create --project src/Acme.Ticketing.Api --audience acme-ticketing-api \
    --name ada --role organizer-admin \
    --claim tenant_id=0193f1d2-0000-7000-8000-000000000001 --claim "name=Ada Lovelace" \
    --valid-for 8h
  ```

  The tool stores a per-developer signing key in the Api project's **user secrets**
  (`Authentication:Schemes:Bearer:SigningKeys`, never committed) and the committed
  `appsettings.Development.json` holds only the non-secret `ValidIssuer: dotnet-user-jwts` and
  `ValidAudiences: [acme-ticketing-api]`. Startup validation (R23) refuses signing keys outside
  Development and Testing, so the mechanism cannot reach production.
  `dotnet user-jwts create` with `--name ada` sets `sub = ada`; `--claim "name=Ada Lovelace"` sets the
  display name.
- **Integration tests**: a `TestTokens` helper creates tokens with `JsonWebTokenHandler` and a fixed
  test key that `ApiFactory` supplies through the same settings section
  (`Authentication:Schemes:Bearer:SigningKeys:0:*`, `ValidIssuer`, `ValidAudiences`), so tests
  exercise the production code path. The helper can make expired, wrongly signed, wrong-issuer and
  wrong-audience tokens for the 401 cases.
- **Test hosts in other environments**: feature 001 tests also start `Production` and `Staging`
  hosts (error format, JSON logs, security headers, docs switch, seeder). The startup rules in R23
  refuse `SigningKeys` and a missing `https` `Authority` there, so `ApiFactory` handles those hosts
  differently: it sets a placeholder `https` `Authority`, puts no keys in settings, and supplies the
  same test key **in code** through `PostConfigure<JwtBearerOptions>` (`TokenValidationParameters`
  signing key, issuer and audience, plus a fixed `Configuration` so no metadata is fetched). The
  validated settings stay exactly as production sees them, and these hosts still accept
  `TestTokens`. Tests that create their own factory use `ApiFactory.CreateClient(token)` to send a
  token.
- **Alternatives considered**: A Keycloak container in Compose (heavier, slower first run, and a
  second technology to learn just to get a token; can be added later under a Compose profile);
  a development-only "/dev/token" endpoint (an unauthenticated token mint inside the service is a
  production risk even when guarded by environment).

## R25. Claims the service reads (FR-104, FR-107, FR-110)

- **Decision**: Claim names are settings (`Identity:Claims:*`), because each provider names them
  differently (pluggable `I01`):

  | Purpose | Setting | Default | Rule |
  |---|---|---|---|
  | User identifier | `Identity:Claims:UserId` | `sub` | Required, 1–100 chars (R23). Recorded as actor. |
  | Display name | `Identity:Claims:DisplayName` | `name` | Optional. Trimmed, cut to 200 chars. Missing → actor shown by identifier only. |
  | Organizer | `Identity:Claims:Tenant` | `tenant_id` | Exactly one value, a non-empty GUID. Anything else → no organizer → 403 (spec edge case). |
  | Roles | `Identity:Claims:Roles` | `role` | Zero or more values. Unknown values are ignored. |

  Email claims are never read, so an email address can't reach the actor fields or the audit
  trail (FR-114). Role names expected from the provider are fixed in code:
  `organizer-admin`, `event-manager`, `door-staff` (R27).
- **Rationale**: `dotnet user-jwts` and most OIDC providers emit `sub`, `name` and `role` as flat
  claims; Cognito (`cognito:groups`) or Keycloak (mapped client roles) are covered by changing a
  setting, not code. A tenant claim that isn't a GUID is rejected because organizer identifiers are
  GUIDs (the `tenant_id` column and the organizer list key).
- **Alternatives considered**: `preferred_username` as display name (often an email address, which
  FR-114 forbids); a configurable role-name map (no requirement yet; role names are the contract
  with the provider and documented in the README).

## R26. Where the tenant and the actor come from (`SEC-06`, FR-107, FR-108)

- **Decision**:
  - Application gets two scoped, plain-C# holders, registered by `AddApplication()`:
    - `TenantContext : ITenantContext` with `Use(Guid tenantId)` (once per scope) and
      `HasTenant`. Reading `TenantId` before it is set throws `TenantNotResolvedException`, so a
      query that somehow runs without a tenant **fails closed** instead of matching nothing or
      everything.
    - `CurrentUser : ICurrentUser` with `Use(userId, displayName)`. `ICurrentUser` gains
      `DisplayName` (nullable). Until set, it reports the `"system"` actor, which is correct for
      non-request work (seeding now, background workers in 005).
  - Api adds `RequestIdentityMiddleware` right after `UseAuthentication()`. When
    `HttpContext.User` is authenticated (the token passed validation), it calls
    `CurrentUser.Use(...)` from the user-id and display-name claims and, if the tenant claim holds
    exactly one non-empty GUID, `TenantContext.Use(...)`. It never reads headers, query, route or
    body. An anonymous or rejected-token request leaves both unset.
  - Infrastructure removes `ConfiguredTenantContext`, `SystemCurrentUser`, `TenancyOptions` and the
    `Tenancy:DefaultTenantId` setting (FR-124). The `Tenant` named query filter, the tenant
    stamping interceptor and the soft-delete filter from feature 001 stay unchanged: they already
    read `ITenantContext` per query (research R8).
  - Non-request scopes (the development seeder now, hosted workers in 005) call
    `TenantContext.Use(organizerId)` explicitly for the organizer they work for, one scope per
    organizer, which is how `SEC-06` "every background job is tenant-scoped" will be met.
- **Rationale**: The holders keep Domain, `EventService`, repositories and the `DbContext`
  unchanged apart from DI registration (FR-126), and the scoped holder works for both HTTP and
  background scopes, which a claims-reading `IHttpContextAccessor` implementation would not.
  Failing closed turns a missing tenant into an error that tests notice, never a silent leak.
- **Alternatives considered**: An `ITenantContext` that reads `IHttpContextAccessor` directly
  (doesn't work in hosted services; hidden dependency on HTTP in Infrastructure); resolving the
  tenant inside the authorization handler (side effects in an authorization handler, and the rate
  limiter, which runs before authorization, would not see it); the Finbuckle.MultiTenant library
  (built for host / route / header strategies and per-tenant options this product doesn't need).

## R27. Permissions, roles and policies (`SEC-02`, FR-110–FR-112)

- **Decision**:
  - Application `Identity/Permissions.cs`: string constants `events:read`, `events:write`,
    `audit:read`. Application `Identity/Roles.cs`: `organizer-admin`, `event-manager`,
    `door-staff`, and one `RolePermissions.For(IEnumerable<string> roles)` map (the FR-110 table,
    the only place it exists). Several roles → union; unknown roles → ignored.
  - Api `Security/AuthorizationSetup.cs`:
    - `FallbackPolicy = RequireAuthenticatedUser()`: any endpoint without an explicit policy
      or `[AllowAnonymous]` still needs a valid token (FR-101).
    - One policy per permission, named after it. Each policy is
      `RequireAuthenticatedUser()` + `PermissionRequirement(permission)` +
      `ActiveOrganizerRequirement`.
    - `PermissionHandler` succeeds when `RolePermissions.For(role claims)` contains the
      permission.
    - `ActiveOrganizerHandler` succeeds when `ITenantContext.HasTenant` and
      `IOrganizerDirectory.IsActiveAsync(tenantId, ct)` (Application interface; Infrastructure
      reads the `organizers` table by primary key with `AsNoTracking`, uncached, so suspension
      takes effect on the next request without a restart, FR-128). The cancellation token is
      `HttpContext.RequestAborted`.
  - Controllers use `[Authorize(Policy = Permissions.X)]` per action. `/health/live` and
    `/health/ready` are mapped with `.AllowAnonymous()`; Swagger is middleware that runs before
    authorization and is only on in Development or when `ApiDocs:Enabled=true`.
  - Check order (FR-112) comes from the pipeline: authentication failure → 401 (challenge);
    any failed requirement → 403 (forbid), whether the cause is a missing permission or an
    unknown/suspended organizer, both decided **before** the action runs and before anything is
    loaded; only then does the action query, and the tenant query filter turns another
    organizer's item into 404. A request that lacks a permission therefore gets 403 whether or not
    the target exists anywhere.
  - Model binding and FluentValidation run inside MVC after the authorization middleware, so a
    caller without permission gets 403, never a 400 that reveals validation rules.
- **Rationale**: Mirrors the `SEC-02` example (fallback policy, permission constants in one place,
  one policy per permission). Keeping the permission/role tables in Application makes them unit
  testable and reusable by later resource-based checks and by service-to-service clients
  (`SEC-03`, Phase 2), which will carry permissions as scopes and need only another handler.
- **Alternatives considered**: `[Authorize(Roles = ...)]` (`I02` chose permission-based; roles
  in attributes scatter the role table across controllers); a claims transformation that adds
  permission claims (works, but runs for every request including anonymous ones and hides the
  mapping in a second place); returning 404 instead of 403 for an unknown organizer (the spec
  chose 403, and the organizer is the caller's own, so nothing is disclosed).

## R28. Organizer list and the feature 001 data (FR-109, FR-124, FR-128, SC-109)

- **Decision**:
  - Domain `Organizer : Entity` (not `ITenantOwned`: it *is* the tenant) with `Name` and `Status`
    (`Active`, `Suspended`) and behaviour `Suspend()` / `Reactivate()` (used by tests and setup
    scripts' equivalent code paths; no API). Table `organizers`. The organizer identifier is the
    `id` column and equals the `tenant_id` claim value.
  - Migration `AddOrganizersAndAuditTrail`:
    1. creates `organizers`;
    2. inserts the 001 default organizer `0193f1d2-0000-7000-8000-000000000001` as
       `Default organizer`, `Active`, and then one `Active` organizer named `Organizer <id>` for
       **every other distinct `events.tenant_id`**, so an environment that had changed the 001
       default still keeps all its events (SC-109), with `ON CONFLICT DO NOTHING` so the step is
       safe to re-run;
    3. adds foreign keys `events.tenant_id → organizers.id` and
       `audit_records.tenant_id → organizers.id` (`ON DELETE RESTRICT`), so no organizer can be
       removed while it owns data;
    4. creates `audit_records` and its append-only triggers (R30).
    The migration is additive and backward compatible: 001 code keeps working against the new
    schema (it only writes events for an organizer that now exists).
  - Organizers are added, renamed, suspended and reactivated by versioned SQL scripts or later
    migrations (spec FR-128). `docs/operations/organizers.md` holds the three SQL statements an
    operator runs (insert, suspend, reactivate) as the documented procedure.
  - Development seed data (Development and Testing only, `DAT-06`) adds two more organizers with
    fixed IDs: `Second demo organizer` (active) and `Suspended demo organizer` (suspended), so
    isolation and suspension can be tried locally. Sample events stay on the default organizer.
- **ID and `D04`**: `Organizer.Id` is the provider's `tenant_id` value, not a generated UUID v7.
  This is the one deviation from constitution IV in this feature; plan.md Complexity Tracking
  records why (the tenant key must equal the claim) and the rejected alternative (a v7 key plus a
  separate external tenant column).
- **Rationale**: Delivers FR-124 without moving any event row, and makes the FK a database-level
  guarantee that every event belongs to a known organizer (`DAT-05`).
- **Alternatives considered**: Inserting only the configured default (fails or orphans events where
  the setting was changed); a management endpoint (out of scope by clarification); caching the
  organizer status (Phase 2 `INT-04`; a cache would have to be invalidated on suspension to keep
  "next request" semantics, so the seam is `IOrganizerDirectory` and a cached decorator later).

## R29. Audit records: what writes them (`SEC-07`, FR-114, FR-115)

- **Decision**:
  - Domain marker `IAuditable` with an explicitly implemented `string AuditItemType` (`Event`
    returns `"event"`; explicit implementation keeps it out of the EF model and the API).
  - Infrastructure `AuditTrailInterceptor` (`SaveChangesInterceptor`), registered **first**, before
    the soft-delete, tenant-stamping and version interceptors, so it still sees a delete as
    `Deleted`. For each `IAuditable` entry:
    - `Added` → `AuditRecord` with action `<type>.created`;
    - `Modified` → `<type>.updated` with `changes`: every mapped property whose original value
      differs from its current value, excluding persistence-managed fields (`Id`, `TenantId`,
      `Version`, `CreatedAt/By`, `UpdatedAt/By`, `IsDeleted`, `DeletedAt/By`). Names are camelCase,
      the same keys the API uses (`title`, `startsAt`). Values are written as strings in the API's
      format (timestamps `yyyy-MM-ddTHH:mm:ss.ffffffZ`) or `null`. An update that changes nothing
      gets an empty list (spec edge case);
    - `Deleted` → `<type>.deleted`, no changes.
    The record takes the actor from `ICurrentUser` (identifier + display name), the time from
    `TimeProvider`, the correlation ID from `ICorrelationContext`, and outcome `succeeded`; its
    `TenantId` is stamped by the existing tenant-stamping interceptor like any other tenant-owned
    insert.
  - The records are added to the same `SaveChanges`, which EF Core runs in one database
    transaction, so a failed save (version conflict, constraint violation, connection loss) leaves
    neither the change nor its record (FR-115). The delete retry loop (`EventService.DeleteAsync`)
    discards pending changes before retrying, and the interceptor runs again on the retried save, so
    a successful delete still has exactly one record.
  - Refused requests never reach `SaveChanges`, so they write no record; the existing
    `ErrorResponseLoggingMiddleware` logs them once (FR-115, FR-125).
  - The interceptor also throws if any tracked `AuditRecord` is `Modified` or `Deleted`, a code-level
    guard in front of the database rule (R30).
  - Correlation ID outside a request (seeding, future workers): `CorrelationContext` starts with a
    generated UUID v7 value that the middleware overwrites for HTTP requests, so every audit record
    has one.
  - Later features add domain actions that are not plain create/update/delete (refunds, price
    changes) through an Application `IAuditTrail.Record(...)` that adds a record to the current unit
    of work. It is **not** built in 002 (no use yet); the interceptor and the `AuditRecord.Create`
    factory are the shared parts it will use.
- **Rationale**: One central place audits every auditable entity, so a new resource is audited by
  implementing `IAuditable`, and "same transaction" is structural rather than a convention each
  service must remember. This is the `SEC-07` checklist example.
- **Alternatives considered**: Explicit `audit.Record(...)` calls in each service method (easy to
  forget; duplicated change-diff code); a database trigger that writes audit rows (can't see the
  actor, display name or correlation ID without session variables, and is provider-specific
  logic); writing audit records after commit or through a queue (breaks "same transaction",
  FR-115).

## R30. Append-only storage rule (FR-116, SC-104)

- **Decision**:
  - The migration creates, on PostgreSQL, a function `audit_records_block_change()` and two
    triggers: `BEFORE UPDATE OR DELETE ... FOR EACH ROW` and `BEFORE TRUNCATE ... FOR EACH
    STATEMENT`, both raising `audit records are append-only` (SQLSTATE `P0001`). They apply to every
    role, including the table owner the service connects as.
  - The SQL is emitted with `migrationBuilder.Sql(...)` inside a check on
    `migrationBuilder.ActiveProvider`, the same provider rule as research R9: another provider adds
    its own equivalent when it is implemented.
  - No repository, service or endpoint can update or delete audit records: the read side is a
    read-only `IAuditRecordReader`. `AuditRecord` has private setters and no method that changes
    it, and the interceptor (R29) throws if the generic repository is ever used to update or remove
    one. An
    integration test checks that the OpenAPI document has only `GET` under `/api/v1/audit-records`.
  - Integration tests reset the database with Respawn, which deletes rows. The test reset runs
    `SET session_replication_role = replica` on its own connection first, which disables user
    triggers for that session only and needs superuser rights (the Testcontainers user has them;
    the service's runtime role in a deployed environment must not, which OPS-01 documents in
    Phase 3). A dedicated test checks that an ordinary session's `UPDATE`, `DELETE` and `TRUNCATE`
    on `audit_records` all fail.
- **Rationale**: FR-116 requires protection "by the storage rules, not only by the absence of an
  operation". Triggers protect against the owner role too, which `REVOKE` alone would not.
- **Alternatives considered**: `REVOKE UPDATE, DELETE` from the application role only (the owner
  keeps the rights, and local development connects as owner); a separate audit database or
  append-only log store (a second store to back up and keep consistent; breaks the single
  transaction).

## R31. Audit list endpoint (FR-127, SC-110)

- **Decision**: `GET /api/v1/audit-records`, policy `audit:read`. Offset paging like events
  (`page`, `pageSize` default 20, max 100; `meta` holds paging). Order fixed: `occurredAt` desc,
  then `id` desc (UUID v7, so later records sort first on ties). Allow-listed query parameters:
  `page`, `pageSize`, `itemType`, `itemId`, `actorId`, `action`, `occurredFrom` (inclusive),
  `occurredTo` (exclusive). Any other parameter, including `sort`, → 400 through the existing
  `AllowedQueryParameters` filter (FR-127). Timestamps use the strict UTC binder from 001 (R5).
  The tenant query filter scopes the list; listing writes no record.
  Indexes: `(tenant_id, occurred_at desc, id desc)` for the default list and time range;
  `(tenant_id, item_type, item_id, occurred_at desc)` for "history of one item";
  `(tenant_id, actor_id, occurred_at desc)` for "what did this user do". The action filter uses
  the first index plus a filter, which is enough at the SC-110 size (10 000 records). The
  performance test seeds 10 000 records and is tagged `Category=Performance` (local only, like
  SC-005).
- **Rationale**: Same paging and filter rules as the reference resource (`API-09`), so the future
  organizer portal reuses its list component.
- **Alternatives considered**: Cursor paging (`API08` keeps offset for admin lists); a `sort`
  parameter (no requirement; newest first is the question organizers ask).

## R32. Rate limiting (`API-11`, FR-119–FR-121)

- **Decision**:
  - ASP.NET Core's built-in rate limiter (`Microsoft.AspNetCore.RateLimiting`, shared framework).
    One `GlobalLimiter`: a `PartitionedRateLimiter` keyed by
    `user:<user id>` when `HttpContext.User` is authenticated, otherwise `ip:<remote address>`
    (`ip:unknown` when absent). Each partition is a **fixed window** limiter with
    `QueueLimit = 0`. Authenticated: `RateLimiting:Authenticated:PermitLimit` (default 100) per
    `RateLimiting:Authenticated:WindowSeconds` (default 60). Anonymous:
    `RateLimiting:Anonymous:PermitLimit` (30) per `RateLimiting:Anonymous:WindowSeconds` (60).
    Typed, validated options (1–100 000 permits; 1–3 600 s).
  - Pipeline position: after `UseAuthentication()` and `RequestIdentityMiddleware`, before
    `UseAuthorization()`. A rejected token leaves the user unauthenticated (the JWT handler only
    fails the authentication result; the 401 is sent later by authorization), so it counts under
    its address, as the clarification requires. Anonymous requests are limited before they get
    their 401, so credential guessing is limited too.
  - The remote address is the connection address after `UseForwardedHeaders`, which trusts only
    `ForwardedHeaders:KnownNetworks` (001 research R15), so a caller can't pick its own partition.
  - `OnRejected`: status 429, `Retry-After` header in whole seconds from the lease's
    `RetryAfter` metadata, and a ProblemDetails body written through `IProblemDetailsService`
    (title `Too many requests`, `detail` naming the seconds to wait, `traceId`, `correlationId`).
    The request never reaches MVC, so no business logic and no audit record (FR-120).
  - `/health/live` and `/health/ready` are mapped with `.DisableRateLimiting()` (FR-121). CORS
    preflights are answered by the CORS middleware before the limiter and are not counted.
    Later features add stricter per-endpoint policies with `[EnableRateLimiting("...")]`
    (purchase in 004).
  - Counters are per instance (spec assumption). A shared limit needs the Phase 2 Redis cache
    (`INT-04`); the partition key function is the seam.
  - The default `ApiFactory` sets very high limits so ordinary tests never hit them; the rate-limit
    tests create their own factory with small limits.
- **Rationale**: Built into the shared framework (no new package), and the checklist example is
  `AddRateLimiter` with a fixed window.
- **Alternatives considered**: Sliding window or token bucket (smoother, but the spec describes a
  window that resets and asks for the wait time, which fixed windows report exactly);
  AspNetCoreRateLimit (third-party, superseded by the built-in limiter); per-organizer limits (not
  requested; per-user limits already stop one script from starving others).

## R33. CORS (`API-12`, FR-122, FR-123)

- **Decision**: Built-in CORS middleware with one default policy built from typed options:
  `Cors:AllowedOrigins` (string array, default empty), `Cors:AllowCredentials` (default `false`),
  `Cors:PreflightMaxAgeSeconds` (default 600). Methods `GET, POST, PUT, DELETE`; request headers
  `Authorization, Content-Type, X-Correlation-ID`; exposed headers
  `X-Correlation-ID, Location, Retry-After, api-supported-versions`. Validation fails startup when
  an origin is not an absolute `http`/`https` origin without path, query or trailing slash, and
  when `*` appears together with `AllowCredentials=true` (FR-123, message names `Cors:AllowedOrigins`
  and `Cors:AllowCredentials`). `*` without credentials is accepted, but the README advises against
  it. With an empty list, the policy permits no origin (FR-122). `UseCors()` runs after
  `UseRouting()` and before `UseAuthentication()`, so a preflight from any origin is answered
  (with or without permission headers) before authentication and rate limiting and is never logged
  as an authentication failure.
- **Rationale**: The checklist example; frontend features use a backend-for-frontend (`FE07`), so
  browsers rarely call the API directly and the empty default is safe.
- **Alternatives considered**: Per-endpoint policies (no need yet); reflecting any origin with
  credentials (forbidden by `API-12`).

## R34. OpenAPI: security scheme applied (`API-03`, FR-106)

- **Decision**: The existing `Bearer` scheme (001 research R11) gets applied: a new
  `AuthorizationOperationFilter` adds a `Bearer` security requirement and the 401 and 403
  ProblemDetails responses to every operation that has no `[AllowAnonymous]`, and documents the
  required permission in the operation description (`Requires permission: events:write`). The
  `ProblemDetailsOperationFilter` adds 429 to every operation. Swagger UI shows the **Authorize**
  button, where a developer pastes a token from R24, and sends it on "Try it out"
  (`persistAuthorization` on in Development).
- **Alternatives considered**: An OAuth2 authorization-code flow in Swagger UI (needs a real
  identity provider and a public client registration; unnecessary for local tokens).

## R35. Error responses for 401, 403 and 429 (`API-06`, FR-125)

- **Decision**: The 001 pipeline already turns empty-body error statuses into ProblemDetails with
  `traceId` and `correlationId` (`UseStatusCodePages` + `IProblemDetailsService`, research R10),
  and the authorization middleware's challenge and forbid write empty bodies, so 401 and 403 need
  no new formatter. The 401 keeps the scheme's `WWW-Authenticate: Bearer` header (with
  `error="invalid_token"` when a token was rejected; the error description is not sent, so token
  contents never leave the server). 429 is written by `OnRejected` (R32). `Cache-Control: no-store`
  already covers every `/api` response, including errors (FR-125). The existing
  `ErrorResponseLoggingMiddleware` logs each refusal once at Warning, with correlation ID and,
  where known, `UserId`. The `Authorization` header is already masked and never logged
  (`SEC-05`); the JWT handler's failure messages hide token contents because IdentityModel PII
  logging stays off, and its own log category is `Microsoft.*` at Warning.
- **Alternatives considered**: Custom `OnChallenge` / `OnForbidden` writers (would duplicate the
  central format).

## R36. Testing approach (`TST-03`, `TST-04`, SC-101–SC-106)

- **Decision**:
  - `TestTokens` (R24) issues tokens for any user, organizer and roles; `TestData` inserts the
    organizers each test needs (A, B, a suspended C) after the Respawn reset.
  - An **endpoint matrix** test (`AuthorizationMatrixTests`) enumerates every endpoint from
    `EndpointDataSource` and fails if one is neither `[AllowAnonymous]` nor bound to a permission
    policy; then, for each protected operation, a `[Theory]` checks: no token → 401, token without
    the permission → 403, token for organizer B on organizer A's item → 404 (FR-113, SC-102).
    Endpoints whose controller lives in the test assembly (`TestOnlyController`, `api/test/*`) are
    left out: they exist only in the test host. `TestOnlyController` is marked `[AllowAnonymous]`
    so the 001 error, timeout, outage and logging tests that call it keep working.
  - Header checks on refusals: 401, 403 and 429 responses carry `Cache-Control: no-store` like every
    other `/api` response (FR-125, `API-13`).
  - Identity-provider independence (spec edge case): a host whose `Authority` points at an
    unreachable `https` address still starts, and `/health/ready` returns 200.
  - Isolation tests send organizer B's ID in a header, the query string and an extra body field
    and check it is ignored (SC-101). Role tests walk the FR-110 table. Audit tests check one
    record per create/update/delete, none on refusals, and none after a lost version race
    (SC-103). The append-only test (R30) covers SC-104. Rate-limit tests (SC-105) and CORS tests
    (SC-106) use their own `ApiFactory`. Startup-validation tests cover the new settings.
  - Unit tests: `RolePermissions`, `TenantContext`, `CurrentUser`, `AuditRecord.Create`,
    `Organizer`, and the audit list service; these keep Domain + Application coverage ≥ 80 %.
  - The SC-107 performance test from 001 runs with a token, and a new SC-110 test seeds 10 000
    audit records (both `Category=Performance`, local only).
- **Rationale**: The matrix test makes `TST-04` hold for endpoints that later features add, instead
  of depending on each feature remembering three tests.

## R37. Documentation and ADRs (`DEL-05`, `OPS-04`)

- **Decision**: New ADRs: `0011` JWT bearer from settings and local tokens (R23–R25); `0012`
  tenant resolution, permission policies and the organizer list (R26–R28); `0013` audit trail by
  interceptor with append-only triggers (R29–R30); `0014` rate limiting and CORS (R32–R33).
  `docs/architecture.md` adds the authentication / tenant / authorization steps to the request
  flow diagram and the audit write path. README: getting a local token, the role table, the
  claim settings, and the new configuration keys. `docs/compliance-report.md`: `SEC-01`, `SEC-02`,
  `SEC-07`, `TST-04`, `API-11`, `API-12` to Pass; `SEC-06`, `TST-03`, `API-03`, `API-06` from
  partial to Pass, each with files and tests.
