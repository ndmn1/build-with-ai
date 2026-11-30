# Implementation Plan: Multi-Tenancy, Authentication, Authorization and Audit Trail

**Branch**: `002-tenancy-auth-audit` | **Date**: 2026-12-01 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `specs/002-tenancy-auth-audit/spec.md`

## Summary

Turn the anonymous, single-organizer service from feature 001 into a multi-tenant resource server.
Callers present a JWT from the configured OIDC provider (`I01`), bound from the framework's
`Authentication:Schemes:Bearer` settings. Developers get local tokens from `dotnet user-jwts`. A
small middleware copies the validated `sub`, `name` and `tenant_id` claims into scoped
Application holders (`CurrentUser`, `TenantContext`). The 001 tenant query filter, tenant stamping
and actor stamping read these holders, so Domain, `EventService` and repositories stay as they are.
Authorization is permission-based (`I02`): a fallback policy requires a signed-in user, there is
one policy per permission (`events:read`, `events:write`, `audit:read`), and every policy also
requires the caller's organizer to be on a new `organizers` list and active. That lookup is a
primary-key read, so suspension takes effect on the next request.

A `SaveChanges` interceptor writes an append-only `audit_records` row for every create, update
(with field-level old/new values) and delete of an `IAuditable` entity, in the same transaction as
the change. PostgreSQL triggers reject `UPDATE`, `DELETE` and `TRUNCATE` on that table.
Organizer administrators list their own records through `GET /api/v1/audit-records`. The built-in
rate limiter partitions by user or, for anonymous or rejected credentials, by client address.
Health checks are exempt from it. CORS allows only configured origins and refuses "any origin with
credentials" at startup. The migration registers the 001 default organizer (and any other
organizer ID found in `events`) so no event is lost, then the `Tenancy:DefaultTenantId` setting is
removed. Decisions and alternatives are in [research.md](research.md) (R23–R37).

## Technical Context

**Language/Version**: C# 14 / .NET 10 (LTS), SDK pinned in `global.json` (unchanged from 001)

**Primary Dependencies**: as in 001, plus `Microsoft.AspNetCore.Authentication.JwtBearer` 10.0.x
(Api). Rate limiting (`Microsoft.AspNetCore.RateLimiting`), CORS and authorization are part of the
ASP.NET Core shared framework. Tests create tokens with `Microsoft.IdentityModel.JsonWebTokens`,
which JwtBearer brings in transitively. Lock files are updated on purpose for the new package.

**Storage**: PostgreSQL 18 via EF Core 10. New tables `organizers` and `audit_records` (`jsonb`
changes), FKs from `events` and `audit_records` to `organizers`, and append-only triggers, all in
one additive migration `AddOrganizersAndAuditTrail`.

**Testing**: xUnit v3, NSubstitute, Shouldly, Testcontainers.PostgreSql, Respawn (reset disables
user triggers for its own session), ArchUnitNET. New `TestTokens` helper, an endpoint
authorization matrix test, and isolation, role, audit, append-only, rate-limit, CORS, startup
validation and migration tests (research R36).

**Target Platform**: Linux container (chiseled, non-root), unchanged

**Project Type**: Web service (REST API), single backend solution

**Performance Goals**: SC-107: p95 < 1 s for event list and get with 10 000 events, now including
token validation, the organizer lookup and audit writes. SC-110: p95 < 1 s for the audit list
with 10 000 records. Both on a developer machine, `Category=Performance`.

**Constraints**: 0 build warnings. Tenant only from the validated token. Fail closed when no
tenant is set. Audit rows in the same transaction and append-only at the database level. No
token content in logs or responses. Signing keys never outside Development/Testing. Migrations are
additive and backward compatible with 001 code. Readiness is not tied to the identity provider.

**Scale/Scope**: 6 endpoints (5 events + 1 audit list) plus 2 health endpoints. 2 new entities,
3 roles, 3 permissions, 1 migration, 4 ADRs. 7 checklist items delivered and 4 completed
(table below).

No `NEEDS CLARIFICATION` remains. All open choices are resolved in [research.md](research.md).

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Principle | How this plan complies | Status |
|---|---|---|
| **I. Clean Architecture & One Composition Root** | `Organizer`, `AuditRecord`, `AuditChange` and `IAuditable` are plain C# in Domain. Roles, permissions, `RolePermissions`, the `TenantContext` / `CurrentUser` holders, `IOrganizerDirectory`, `IAuditRecordReader` and the audit list service are in Application. EF configurations, the audit interceptor, the organizer directory, the migration and triggers are in Infrastructure. JWT, policies, handlers, rate limiter, CORS, the identity middleware and the audit controller are in Api. New registrations go only through `AddApplication()`, `AddInfrastructure()` and `AddApi()` / `UseApi()`, which call helper extensions (`AddApiAuthentication`, `AddApiAuthorization`, `AddApiRateLimiting`, `AddApiCors`) the way `AddApiDocs` does. `Program.cs` is unchanged (`CB-03`). Mapperly maps entity → `AuditRecordResponse` and request → query. Entities are created only through `Organizer.Create` / `AuditRecord.Create`, and no entity appears in a response (`A03`, `API-08`). Provider-specific SQL (triggers) appears only inside the migration, guarded by `ActiveProvider` (`DAT-02`). The existing ArchUnitNET rules cover the new types (`TST-05`). | ✅ |
| **II. Tenant Isolation (NON-NEGOTIABLE)** | The tenant comes only from the validated `tenant_id` claim, copied by `RequestIdentityMiddleware` after authentication. Headers, query, route and body are never read (research R26). The `Tenant` named filter covers `Event` and `AuditRecord`. `TenantId` is stamped on insert and immutable. An unset tenant throws, so queries fail closed. An unknown or suspended organizer gets 403 before any data is read. Another organizer's item gets 404 (filter). Rate-limit partitions are per user. No cache, file or job exists yet. The seeder sets its tenant explicitly, which is the pattern for 005 workers. `TST-04`: an endpoint-enumerating matrix test checks 401/403/404 for every protected operation (R36). | ✅ |
| **III. Secure by Default** | JWT bearer from settings, with authority and audience. Production must name an authority. Local signing keys are refused outside Development/Testing (`SEC-01`). The fallback policy requires an authenticated user. Permission constants and the role map are each in one place. There is one policy per permission, and the handlers check permission and organizer, with ownership enforced by the tenant filter → 404 (`SEC-02`). The `user-jwts` signing key lives in user secrets, and nothing new is committed (`CB-05`). The masking policy already covers `Authorization` and `Token`. Email claims are never read. IdentityModel PII logging stays off (`SEC-05`). Rate limiting per user / IP from configuration, 429 + `Retry-After` in ProblemDetails, health exempt (`API-11`). CORS allows only configured origins, and startup fails on `*` with credentials (`API-12`). `Cache-Control: no-store` on all `/api` responses is unchanged (`API-13`). `SEC-08` scans run on the new package. | ✅ |
| **IV. Audit Trail & Data Integrity** | `AuditRecord` holds actor (id + display name), action, item type, item id, time, outcome and correlation ID, with field changes for updates. The interceptor adds it to the same `SaveChanges`, so it is in the same transaction (`SEC-07`, FR-115). Append-only: no update or delete path in code (interceptor guard) and PostgreSQL triggers on UPDATE/DELETE/TRUNCATE (FR-116). The constitution's minimum audited actions (refunds, price changes, user/permission management) don't exist yet; their features add them through the same trail (spec Assumptions). New entities derive from `Entity` (created/updated stamps, version) (`D06`, `D07`). `AuditRecord` gets a UUID v7 ID (`D04`). `Organizer` keeps the ID the identity provider puts in `tenant_id`, which may not be v7: a justified deviation from `D04`, recorded in Complexity Tracking. `Organizer` and `AuditRecord` are hard-delete-by-policy entities that are never deleted (FK `RESTRICT`, triggers) (`D05`). PK, FK, check constraint, max lengths and indexes are in mappings and the migration (`DAT-05`). The migration is additive and never auto-applied in Production (`DAT-03`). Seed organizers are idempotent and Development/Testing only (`DAT-06`). | ✅ |
| **V. Uniform API Contract** | `GET /api/v1/audit-records`: kebab-case plural noun, read-only (`API-02`, `API-14`). The envelope comes from the existing filter (`API-05`). 401/403/429 use ProblemDetails with `traceId` / `correlationId` through the existing status-code-pages path and the rate limiter's `OnRejected` (`API-06`, `API-07`). FluentValidation for `ListAuditRecordsRequest` (`API-04`). Offset paging 20/100, fixed order with ID tie-break, allow-listed filters, unknown → 400 (`API-09`). The `Bearer` scheme is applied to protected operations, with 401/403/429 documented (`API-03`). Events shapes are unchanged (`API-01`, FR-126). Idempotency keys (`API-10`) remain in 004. | ✅ |
| **VI. Observable & Resilient Operations** | New code logs through `ILogger<T>` source-generated messages (`OBS-01`). Refusals are logged once with correlation ID and user ID by the existing middleware. The `UserId` enricher now shows the real user (`OBS-03`). The correlation ID goes on every audit record, and non-request scopes get a generated one (`OBS-02`). The organizer lookup and audit list forward `CancellationToken` (CA2016 stays an error) (`OBS-06`). Readiness stays database-only, and identity-provider outages don't fail it. JWT key fetches go through `HttpClient`, so they get the 001 outbound correlation handler and OpenTelemetry HTTP spans (`OBS-05`). | ✅ |
| **VII. Verified Quality & Delivery** | New settings are typed and validated at startup with key-naming messages (`CB-04`). The package is added centrally and lock files are regenerated deliberately (`CB-08`). Format and 0 warnings (`CB-06`, `CB-07`). Unit tests for roles, holders, `AuditRecord`, `Organizer` and the audit service keep Domain + Application coverage ≥ 80 % (`TST-01`, `TST-02`). Integration tests add authentication, isolation, audit and migration coverage on Testcontainers (`TST-03`). README, architecture doc and ADRs 0011–0014 are updated (`DEL-05`). The compliance report is updated per item (`OPS-04`). | ✅ |
| **VIII. Frontend Apps** | N/A: backend-only feature. The contract it fixes (Bearer token, 401/403/429 ProblemDetails, CORS allow-list, audit list) is what the 008 backend-for-frontend and generated client will use. | N/A |
| **Stack table** | Every choice comes from the Effective Answers: JWT / OIDC pluggable (`I01`), permission policies (`I02`), shared DB + `TenantId` (`I04`), audit trail (`SEC04`), rate limiting and CORS (`API07.RATE`, `API07.CORS`). `dotnet user-jwts` is SDK tooling for local tokens and replaces no Effective Answer. | ✅ |
| **Phase 2 / 3 deferrals** | No service-to-service auth (`SEC-03`): permission handlers are role-agnostic, so a scope-based handler for client credentials can be added later. No cache: `IOrganizerDirectory` is the seam for a cached decorator. Rate limits are per instance: the partition key is the seam for a Redis-backed limiter (`INT-04`). No retention job and no deployed-role setup (OPS-01/OPS-02, Phase 3). | ✅ |

**Gate result (pre-research)**: PASS against constitution v1.1.1. The two 001 Complexity Tracking
entries (anonymous endpoints and configured tenant) are **resolved** by this feature and are not
carried forward.

**Gate result (post-design re-check)**: PASS with one justified deviation. [data-model.md](data-model.md) keeps `TenantId` out
of every request and response, including `AuditRecordResponse`. [contracts/](contracts/) documents
401/403/429 in the standard format. The audit list is read-only. The migration is additive and
keeps every 001 event. The externally assigned `Organizer.Id` (`D04`) is recorded in Complexity
Tracking.

## Checklist items delivered by this feature

`docs/compliance-report.md` records the evidence.

| Area | Items | Notes |
|---|---|---|
| Security | SEC-01, SEC-02, SEC-07; SEC-06 **completed** | SEC-06: claim-based tenant source now; cache, file and job scoping rules apply when those arrive |
| Testing | TST-04; TST-03 **completed** | TST-03: authentication integration tests added |
| API | API-11, API-12; API-03 and API-06 **completed** | API-03: security scheme applied. API-06: 401/403/429 shapes verified (422 arrives in 004) |
| Delivery / Ops | DEL-05, OPS-04 kept current | ADRs 0011–0014, README, architecture doc, compliance report |

Not in 002: API-10 (004), INT-01 (005), INT-03 (004), SEC-04 and INT-08 (by 007), SEC-03 (Phase 2).

## Project Structure

### Documentation (this feature)

```text
specs/002-tenancy-auth-audit/
├── spec.md
├── plan.md                  # This file
├── research.md              # Phase 0 decisions (R23–R37)
├── data-model.md            # Organizer, AuditRecord, identity model, Event changes
├── quickstart.md            # Validation guide
├── contracts/
│   ├── security-http.md     # Credential, permissions, check order, 401/403/429, rate limits, CORS, OpenAPI
│   ├── audit-records-api.md # GET /api/v1/audit-records
│   └── configuration.md     # New and removed settings
├── checklists/
│   └── requirements.md
└── tasks.md                 # Phase 2 (/speckit-tasks; not created here)
```

### Source Code (repository root)

> **Layout:** paths are relative to `backend/` unless they start with `docs/` or `specs/`
> (constitution v1.1.1). New files are marked `+`, changed files `~`, removed files `-`.

```text
src/
├── Acme.Ticketing.Domain/
│   ├── Common/
│   │   ├── Entity.cs                         ~ protected Entity(Guid id) for externally assigned IDs
│   │   └── IAuditable.cs                     + AuditItemType marker
│   ├── Events/Event.cs                       ~ implements IAuditable ("event")
│   ├── Organizers/Organizer.cs               + Create, Suspend, Reactivate; OrganizerStatus
│   └── Audit/
│       ├── AuditRecord.cs                    + append-only, Create factory
│       ├── AuditChange.cs                    + field / old / new
│       └── AuditOutcome.cs                   + Succeeded
├── Acme.Ticketing.Application/
│   ├── Abstractions/
│   │   ├── ITenantContext.cs                 ~ HasTenant; TenantId throws when unset
│   │   ├── ICurrentUser.cs                   ~ DisplayName
│   │   └── IOrganizerDirectory.cs            + IsActiveAsync
│   ├── Identity/
│   │   ├── Permissions.cs                    + events:read, events:write, audit:read
│   │   ├── Roles.cs                          + organizer-admin, event-manager, door-staff
│   │   ├── RolePermissions.cs                + the FR-110 table
│   │   ├── TenantContext.cs                  + scoped holder
│   │   ├── CurrentUser.cs                    + scoped holder ("system" until set)
│   │   └── TenantNotResolvedException.cs     +
│   ├── Audit/
│   │   ├── IAuditRecordReader.cs             + SearchAsync (read-only)
│   │   ├── AuditRecordService.cs             + IAuditRecordService.ListAsync
│   │   ├── ListAuditRecordsQuery.cs          +
│   │   ├── AuditRecordModels.cs              + AuditRecordResponse, AuditActorResponse, AuditChangeResponse
│   │   └── AuditRecordMapper.cs              + Mapperly
│   └── DependencyInjection.cs                ~ holders + audit service
├── Acme.Ticketing.Infrastructure/
│   ├── Persistence/
│   │   ├── Configurations/
│   │   │   ├── OrganizerConfiguration.cs     +
│   │   │   ├── AuditRecordConfiguration.cs   + jsonb changes, indexes, FK
│   │   │   └── EventConfiguration.cs         ~ FK to organizers
│   │   ├── Interceptors/AuditTrailInterceptor.cs  + registered first
│   │   ├── Repositories/AuditRecordReader.cs      +
│   │   ├── Organizers/OrganizerDirectory.cs       +
│   │   ├── Migrations/<ts>_AddOrganizersAndAuditTrail.cs  + tables, data, FKs, triggers
│   │   └── Seeding/DevDataSeeder.cs          ~ demo organizers; sets TenantContext
│   ├── Options/TenancyOptions.cs             - removed
│   ├── Tenancy/ConfiguredTenantContext.cs    - removed
│   ├── Tenancy/SystemCurrentUser.cs          - removed
│   └── DependencyInjection.cs                ~ registrations
└── Acme.Ticketing.Api/
    ├── Security/
    │   ├── AuthenticationSetup.cs            + JwtBearer, OnTokenValidated, settings validation
    │   ├── JwtBearerSettings.cs              + typed mirror + validator
    │   ├── IdentityOptions.cs                + claim names, clock skew
    │   ├── RequestIdentityMiddleware.cs      + claims → CurrentUser / TenantContext
    │   ├── AuthorizationSetup.cs             + fallback + one policy per permission
    │   ├── PermissionRequirement.cs          + and handler
    │   ├── ActiveOrganizerRequirement.cs     + and handler
    │   ├── RateLimitingSetup.cs              + partitioned fixed window, OnRejected
    │   ├── RateLimitingOptions.cs            + and validator
    │   ├── CorsSetup.cs                      + default policy
    │   └── CorsOptions.cs                    + and validator
    ├── Controllers/V1/
    │   ├── EventsController.cs               ~ [Authorize(Policy = ...)] per action
    │   └── AuditRecordsController.cs         + GET list
    ├── Contracts/AuditRecords/ListAuditRecordsRequest.cs  + and validator
    ├── Mapping/AuditRecordsApiMapper.cs      +
    ├── Middleware/CorrelationContext.cs      ~ generated default ID
    ├── OpenApi/
    │   ├── AuthorizationOperationFilter.cs   + security requirement, 401/403, permission text
    │   ├── ProblemDetailsOperationFilter.cs  ~ adds 429
    │   └── SwaggerSetup.cs                   ~ scheme description, persistAuthorization
    ├── DependencyInjection.cs                ~ AddApi*/UseCors/UseAuthentication/identity/UseRateLimiter/UseAuthorization; health AllowAnonymous + DisableRateLimiting
    ├── appsettings.json                      ~ remove Tenancy; Authentication, Identity, RateLimiting, Cors defaults
    ├── appsettings.Development.json          ~ ValidIssuer dotnet-user-jwts, ValidAudiences
    └── Acme.Ticketing.Api.http               ~ @token variable, Authorization header

tests/
├── Acme.Ticketing.UnitTests/
│   ├── Domain/Organizers/OrganizerTests.cs                 +
│   ├── Domain/Audit/AuditRecordTests.cs                    +
│   ├── Application/Identity/RolePermissionsTests.cs        +
│   ├── Application/Identity/TenantContextTests.cs          + (and CurrentUser)
│   └── Application/Audit/AuditRecordServiceTests.cs        +
├── Acme.Ticketing.IntegrationTests/
│   ├── Infrastructure/TestTokens.cs                        + JWT factory (valid/expired/forged/wrong aud/iss)
│   ├── Infrastructure/ApiFactory.cs                        ~ test key via settings (Testing/Development) or in code (other environments); high rate limits; CreateClient(token)
│   ├── Infrastructure/TestOnlyController.cs                ~ [AllowAnonymous]; excluded from the matrix (test assembly)
│   ├── Infrastructure/TestData.cs                          ~ organizers A, B, suspended C
│   ├── Security/AuthenticationTests.cs                     + US1
│   ├── Security/AuthorizationMatrixTests.cs                + every endpoint: 401/403/404 (TST-04)
│   ├── Security/TenantIsolationTests.cs                    + US2, SC-101
│   ├── Security/RolePermissionTests.cs                     + US3
│   ├── Security/RateLimitingTests.cs                       + US5, own factory
│   ├── Security/CorsTests.cs                               + US6, own factory
│   ├── Audit/AuditTrailTests.cs                            + one record per change; none on refusal or lost race
│   ├── Audit/AuditAppendOnlyTests.cs                       + triggers refuse UPDATE/DELETE/TRUNCATE
│   ├── Audit/ListAuditRecordsTests.cs                      + paging, filters, isolation, 400s
│   ├── Configuration/StartupValidationTests.cs             ~ auth, rate-limit and CORS settings
│   ├── Persistence/MigrationTests.cs                       ~ 001 data → organizers created, events kept
│   ├── Persistence/DevDataSeederTests.cs                   ~ demo organizers
│   ├── OpenApi/*                                           ~ Bearer applied, 401/403/429 documented, audit GET only
│   ├── Performance/*                                       ~ token on SC-107; new SC-110 audit list
│   └── Events/*, Observability/*, Health/*                 ~ send a token; health stays anonymous
└── Acme.Ticketing.ArchitectureTests/                       ~ (existing rules cover new types)

docs/
├── architecture.md                    ~ auth / tenant / authorization in the request flow; audit write path
├── adr/0011-jwt-bearer-from-settings-and-local-tokens.md          +
├── adr/0012-tenant-from-claims-permission-policies-organizers.md  +
├── adr/0013-audit-trail-interceptor-and-append-only-triggers.md   +
├── adr/0014-rate-limiting-and-cors.md                             +
├── operations/organizers.md          + SQL to add, rename, suspend and reactivate an organizer
└── compliance-report.md              ~
README.md                             ~ local tokens, roles, claim settings, new configuration keys
```

**Structure Decision**: Keep the four Clean Architecture projects and three test projects from
001. Identity concepts that business code may need (permissions, roles, the tenant and user
holders) go in Application. Everything HTTP-specific (JWT handler, policies, rate limiter, CORS,
claims middleware) goes in an Api `Security/` folder. Persistence-specific pieces (organizer
lookup, audit interceptor, triggers) go in Infrastructure.

## Key design notes

- **Request flow** (changes in bold): correlation ID → security headers → forwarded headers →
  request logging → error-response logging → exception handler → status code pages → HSTS/HTTPS →
  Swagger → routing → **CORS** → **authentication** → **request identity (claims → CurrentUser,
  TenantContext)** → **rate limiter** → request body limit → request timeouts →
  **authorization (permission + active organizer)** → controllers (validation → action → envelope).
  Health endpoints: **`AllowAnonymous` + `DisableRateLimiting`**.
- **Why this order**: CORS answers preflights before anything can refuse them (FR-122, edge case).
  Authentication runs before the limiter so valid users get per-user partitions, while rejected
  tokens stay anonymous (clarification Q6). The limiter runs before authorization so anonymous
  floods are cut before 401 work and before the organizer lookup. Authorization runs before MVC
  so 403 precedes model binding, validation and data access (FR-112).
- **Write path**: service → repository → `SaveChanges` → interceptors in order **audit trail** →
  soft delete → tenant stamping → version/actor stamping → one transaction containing the change
  and its audit row. A failure rolls back both.
- **Delete retry** (001 FR-028) is unchanged. Each attempt's pending audit row is discarded with
  the change, and only the successful save keeps one.
- **Non-request work**: create a scope, call `TenantContext.Use(organizerId)` (and optionally
  `CurrentUser.Use(...)`), then work. The seeder does this now, and 005 workers will copy it.
- **Test reset**: Respawn runs with `session_replication_role = replica` on its own superuser
  connection so the append-only triggers don't block it. Nothing in `src/` does this.

## Complexity Tracking

One justified deviation. Both 001 entries (anonymous endpoints, configured tenant source) are
closed by this feature.

| Violation | Why Needed | Simpler Alternative Rejected Because |
|---|---|---|
| `Organizer.Id` is not generated as UUID v7 (constitution IV, `D04`) | The organizer *is* the tenant. Its ID must equal the `tenant_id` claim the identity provider issues, because `events.tenant_id` and `audit_records.tenant_id` reference it and the tenant filter compares against the claim. The provider assigns that value, and it may be any GUID version. | A generated v7 `Id` plus a separate `ExternalTenantId` column means every tenant-owned table would either reference a different key than the claim (so each request needs an extra lookup to translate the claim) or carry two organizer keys. Both add a second source of truth for the tenant. `Organizer` still derives from `Entity`, so it keeps the stamps and version token, and every other entity keeps v7 IDs. |
