---

description: "Task list for feature 002: Multi-Tenancy, Authentication, Authorization and Audit Trail"
---

# Tasks: Multi-Tenancy, Authentication, Authorization and Audit Trail

**Input**: Design documents from `specs/002-tenancy-auth-audit/`

**Prerequisites**: [plan.md](plan.md), [spec.md](spec.md), [research.md](research.md), [data-model.md](data-model.md), [contracts/](contracts/), [quickstart.md](quickstart.md)

**Tests**: Required. The spec (FR-113, SC-101–SC-106, SC-110) and the constitution (principle VII: `TST-01`–`TST-04`) require unit, integration and architecture tests for every acceptance scenario, an endpoint authorization matrix, and Domain + Application line coverage ≥ 80 %. Within each story, write the tests first and confirm they fail before implementing.

**Organization**: Tasks are grouped by user story so each story is its own verifiable increment. Story phases follow spec priority: US1, US2 (P1); US3, US4 (P2); US5, US6 (P3). Several stories build on each other because authentication, tenant resolution and permissions are layers of one request pipeline; see "Dependencies & Execution Order".

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependency on an incomplete task)
- **[Story]**: The user story the task belongs to (US1–US6 from spec.md)
- Field constraints are cited as `data-model.md` `Entity.Field`; settings constraints as `contracts/configuration.md`; HTTP rules as `contracts/security-http.md` / `contracts/audit-records-api.md`. The cited document is canonical; tasks state only what they add.

## Path Conventions

> **Layout:** paths such as `src/...`, `tests/...` and `Directory.Packages.props` are relative to `backend/`. Paths starting with `docs/`, `specs/` or `README.md` are relative to the repository root (constitution v1.1.1).

Four Clean Architecture projects `src/Acme.Ticketing.{Domain,Application,Infrastructure,Api}/` and three test projects `tests/Acme.Ticketing.{UnitTests,IntegrationTests,ArchitectureTests}/`, unchanged from feature 001 (plan.md "Project Structure").

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Add the one new package and refresh the lock files deliberately.

- [X] T001 Add `Microsoft.AspNetCore.Authentication.JwtBearer` (10.0.x, matching the other `10.0.15` ASP.NET Core packages) to `Directory.Packages.props` and a version-less `PackageReference` to `src/Acme.Ticketing.Api/Acme.Ticketing.Api.csproj`; run `dotnet restore` to regenerate the affected `packages.lock.json` files on purpose (plan.md "Technical Context", `CB-08`), then confirm `dotnet restore --locked-mode` and `dotnet build -c Release` pass with 0 warnings

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: The new schema (organizers, audit records, foreign keys, append-only triggers) in one migration, and a test harness that can issue tokens, seed organizers and reset a database whose audit table refuses deletes.

**⚠️ CRITICAL**: No user story work can begin until this phase is complete.

### Tests for the foundation ⚠️ write first, confirm they fail

- [X] T002 [P] Create `OrganizerTests` in `tests/Acme.Ticketing.UnitTests/Domain/Organizers/OrganizerTests.cs`: `Create` keeps the given ID and starts `Active`; empty ID, blank and over-long names throw `DomainValidationException`; names are trimmed; `Suspend` / `Reactivate` change only the status and are idempotent (data-model.md `Organizer.Id`, `Organizer.Name`, `Organizer.Status`, "Organizer" domain behaviour)
- [X] T003 [P] Create `AuditRecordTests` in `tests/Acme.Ticketing.UnitTests/Domain/Audit/AuditRecordTests.cs`: every rule of `AuditRecord.Create` in data-model.md "AuditRecord" domain behaviour, one case per bound (data-model.md `AuditRecord.ActorId`, `AuditRecord.ActorName`, `AuditRecord.Action`, `AuditRecord.ItemType`, `AuditRecord.ItemId`, `AuditRecord.CorrelationId`, `AuditRecord.Changes`, `AuditRecord.OccurredAt`, `AuditRecord.Outcome`), plus a blank `actorName` becoming `null`
- [X] T004 [P] Extend `EntityTests` in `tests/Acme.Ticketing.UnitTests/Domain/Common/EntityTests.cs`: the new `protected Entity(Guid id)` constructor keeps the given ID; the parameterless constructor still assigns a UUID v7

### Domain

- [X] T005 Add a `protected Entity(Guid id)` constructor to `src/Acme.Ticketing.Domain/Common/Entity.cs` for externally assigned IDs (data-model.md "Organizer" `Organizer.Create`)
- [X] T006 [P] Create `Organizer` and `OrganizerStatus` in `src/Acme.Ticketing.Domain/Organizers/Organizer.cs` with `Create(id, name)`, `Suspend()`, `Reactivate()`; not `ITenantOwned` (data-model.md `Organizer.Id`, `Organizer.Name`, `Organizer.Status`)
- [X] T007 [P] Create `AuditOutcome` (`Succeeded`) in `src/Acme.Ticketing.Domain/Audit/AuditOutcome.cs` and the `AuditChange` value object in `src/Acme.Ticketing.Domain/Audit/AuditChange.cs` (data-model.md `AuditRecord.Outcome`, `AuditChange.Field`, `AuditChange.OldValue`, `AuditChange.NewValue`)
- [X] T008 Create `AuditRecord : Entity, ITenantOwned` in `src/Acme.Ticketing.Domain/Audit/AuditRecord.cs`: private setters, only `AuditRecord.Create(...)`, outcome `Succeeded`, `occurredAt` through `Entity.UtcMicroseconds` (data-model.md `AuditRecord.Id`, `AuditRecord.TenantId`, `AuditRecord.OccurredAt`, `AuditRecord.ActorId`, `AuditRecord.ActorName`, `AuditRecord.Action`, `AuditRecord.ItemType`, `AuditRecord.ItemId`, `AuditRecord.Outcome`, `AuditRecord.CorrelationId`, `AuditRecord.Changes`)

### Infrastructure: schema and migration

- [X] T009 [P] Create `OrganizerConfiguration` in `src/Acme.Ticketing.Infrastructure/Persistence/Configurations/OrganizerConfiguration.cs`: table `organizers`, `ValueGeneratedNever` ID, `status` as text, `ck_organizers_status`, no tenant or soft-delete filter (data-model.md `Organizer.Id`, `Organizer.Name`, `Organizer.Status`)
- [X] T010 [P] Create `AuditRecordConfiguration` in `src/Acme.Ticketing.Infrastructure/Persistence/Configurations/AuditRecordConfiguration.cs`: table `audit_records`, `changes` as `jsonb` (camelCase keys `field`, `oldValue`, `newValue`), `outcome` as text, the FK and three indexes from data-model.md "AuditRecord" constraints and indexes, and the `Tenant` named query filter (no soft-delete filter) (data-model.md `AuditRecord.TenantId`, `AuditRecord.ActorId`, `AuditRecord.ActorName`, `AuditRecord.Action`, `AuditRecord.ItemType`, `AuditRecord.ItemId`, `AuditRecord.Outcome`, `AuditRecord.CorrelationId`, `AuditRecord.Changes`)
- [X] T011 Add `fk_events_organizers_tenant_id` (`ON DELETE RESTRICT`) to `src/Acme.Ticketing.Infrastructure/Persistence/Configurations/EventConfiguration.cs` and `DbSet<Organizer>` / `DbSet<AuditRecord>` to `src/Acme.Ticketing.Infrastructure/Persistence/TicketingDbContext.cs` (data-model.md "Changes to Event")
- [X] T012 Generate migration `AddOrganizersAndAuditTrail` in `src/Acme.Ticketing.Infrastructure/Persistence/Migrations/` with `dotnet ef migrations add`, then edit it into the order of research R28: create `organizers`; insert `Default organizer` and one `Organizer <id>` row per other distinct `events.tenant_id` (`ON CONFLICT DO NOTHING`, `created_by`/`updated_by` = `migration`); add the events FK; create `audit_records`; then, inside an `ActiveProvider` check for PostgreSQL, the `audit_records_block_change()` function and triggers `trg_audit_records_no_update_delete` and `trg_audit_records_no_truncate` (research R30, `DAT-02`, `DAT-03`). `Down` drops them in reverse. Confirm `dotnet ef migrations has-pending-model-changes` is clean (data-model.md "Organizer" migration rows, "AuditRecord" constraints)

### Test harness

- [X] T013 Create `TestTokens` in `tests/Acme.Ticketing.IntegrationTests/Infrastructure/TestTokens.cs`: a fixed symmetric test key, issuer and audience; `For(userId, tenantId, roles, displayName)` plus variants for expired, wrongly signed, wrong issuer, wrong audience, no `sub`, over-long `sub`, no / repeated / non-GUID `tenant_id`, built with `JsonWebTokenHandler` (research R24, `contracts/security-http.md` "Credential")
- [X] T014 Update `tests/Acme.Ticketing.IntegrationTests/Infrastructure/ApiFactory.cs`: supply the `TestTokens` key, issuer and audience through `Authentication:Schemes:Bearer:SigningKeys:0:*`, `ValidIssuer` and `ValidAudiences` (the production code path, research R24) for `Testing`/`Development` hosts; for hosts in other environments (`Production`, `Staging`) set a placeholder `https` `Authority`, put no keys in settings and supply the same key, issuer and audience in code through `PostConfigure<JwtBearerOptions>` with a fixed `Configuration` so no metadata is fetched (research R24 "Test hosts in other environments"); make `ResetDatabaseAsync` run `SET session_replication_role = replica` on its own connection before Respawn so the append-only triggers don't block the reset, then re-insert the default organizer (plan.md "Test reset"); expose `CreateClient(string? token)` that sets the `Authorization` header
- [X] T015 Update `tests/Acme.Ticketing.IntegrationTests/Infrastructure/TestData.cs`: `InsertOrganizerAsync(id, name, status)` and fixed organizers A (= default), B and suspended C; make `OtherTenantId` an inserted organizer so existing event inserts satisfy the new FK; add `ReadAuditRecordsAsync(connectionString, itemId)` that reads `audit_records` with raw SQL for later stories (research R36)
- [X] T016 Update `tests/Acme.Ticketing.IntegrationTests/Infrastructure/IntegrationTestBase.cs`: `Client` sends a default token (`organizer-admin` of organizer A, user `test-admin`, display name `Test Admin`), add `AnonymousClient` and `ClientFor(userId, tenantId, roles, displayName)`; point health, docs and anonymous-path tests in `tests/Acme.Ticketing.IntegrationTests/Health/` and `tests/Acme.Ticketing.IntegrationTests/OpenApi/ApiDocsTests.cs` at `AnonymousClient`; mark `tests/Acme.Ticketing.IntegrationTests/Infrastructure/TestOnlyController.cs` `[AllowAnonymous]` so the 001 error, timeout, outage and logging tests that call it keep working (research R36)
- [X] T017 Run the full suite (`dotnet test -c Release --filter "Category!=Performance"`): every feature 001 test and T002–T004 must pass against the new schema before any story starts

**Checkpoint**: Schema migrated, tokens can be issued, feature 001 still green. Endpoints are still anonymous.

---

## Phase 3: User Story 1 - Only signed-in users can use the service (Priority: P1) 🎯 MVP

**Goal**: Every `/api/v1` operation needs a valid JWT from the configured provider; the real user is recorded as actor; developers can get local tokens.

**Independent Test**: Call every event operation with no, expired, foreign-audience, tampered and valid credentials; create an event with a valid credential and check `createdBy` (spec US1).

### Tests for User Story 1 ⚠️ write first, confirm they fail

- [X] T018 [P] [US1] Create `AuthenticationTests` in `tests/Acme.Ticketing.IntegrationTests/Security/AuthenticationTests.cs`: no token, expired, wrong signature, wrong issuer, wrong audience, no `sub`, `sub` over 100 chars → 401 ProblemDetails with `traceId`, `correlationId`, `WWW-Authenticate: Bearer` (`error="invalid_token"` when a token was sent, no error description), `Cache-Control: no-store` and nothing read or changed (US1-1, US1-2, FR-125; research R23, R35, R36); health live/ready answer without a token (US1-4); a host whose `Authority` is an unreachable `https` address still starts and `/health/ready` returns 200 (spec edge case "identity provider unreachable", research R36); create and update with a valid token set `createdBy` / `updatedBy` to the token's `sub` (US1-3, FR-104); a token valid at request start is honoured (spec edge case)
- [X] T019 [P] [US1] Add to `tests/Acme.Ticketing.IntegrationTests/Observability/LoggingTests.cs`: a 401 is logged once at Warning with its correlation ID and no token text, claim values or signature failure reason; an authenticated request's log events carry `UserId` = `sub` (FR-125, `OBS-03`, `SEC-05`)
- [X] T020 [P] [US1] Extend `StartupValidationTests` in `tests/Acme.Ticketing.IntegrationTests/Configuration/StartupValidationTests.cs` with one case per rule in `contracts/configuration.md` "Authentication" and "Identity claims": Production without `Authority`, non-`https` `Authority`, `SigningKeys` in Production, `RequireHttpsMetadata=false` in Production, no audience, empty claim names, `ClockSkewSeconds` outside 0–300; each fails startup naming the key (FR-102, FR-105, `CB-04`). Remove the two `Tenancy:DefaultTenantId` cases only in T037
- [X] T021 [P] [US1] Create `SecurityOpenApiTests` in `tests/Acme.Ticketing.IntegrationTests/OpenApi/SecurityOpenApiTests.cs`: every `/api/v1` operation has the `Bearer` security requirement and documents 401 and 403 ProblemDetails; health operations (if listed) have none (FR-106, `API-03`)
- [X] T022 [P] [US1] Create `CurrentUserTests` in `tests/Acme.Ticketing.UnitTests/Application/Identity/CurrentUserTests.cs`: reports `system` and `null` display name until `Use`; `Use` sets both; a second `Use` throws (data-model.md `ICurrentUser.UserId`, `ICurrentUser.DisplayName`, `CurrentUser`)

### Implementation for User Story 1

- [X] T023 [US1] Add `string? DisplayName` to `src/Acme.Ticketing.Application/Abstractions/ICurrentUser.cs`; create the scoped holder `CurrentUser` with `Use(userId, displayName)` in `src/Acme.Ticketing.Application/Identity/CurrentUser.cs` and register it (as itself and as `ICurrentUser`) in `src/Acme.Ticketing.Application/DependencyInjection.cs`; delete `src/Acme.Ticketing.Infrastructure/Tenancy/SystemCurrentUser.cs` and its registration in `src/Acme.Ticketing.Infrastructure/DependencyInjection.cs`; update NSubstitute setups in `tests/Acme.Ticketing.UnitTests/Application/Events/EventServiceTestBase.cs` if needed (research R26)
- [X] T024 [P] [US1] Create `IdentityOptions` (claim names, clock skew) with a validator in `src/Acme.Ticketing.Api/Security/IdentityOptions.cs` (`contracts/configuration.md` "Identity claims", research R25)
- [X] T025 [P] [US1] Create `JwtBearerSettings`, a typed mirror of `Authentication:Schemes:Bearer`, and its environment-aware validator in `src/Acme.Ticketing.Api/Security/JwtBearerSettings.cs` (`contracts/configuration.md` "Authentication", research R23)
- [X] T026 [US1] Create `AddApiAuthentication` in `src/Acme.Ticketing.Api/Security/AuthenticationSetup.cs`: `AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer()` bound from settings, then post-configure `MapInboundClaims = false`, name and role claim types and `ClockSkew` from `IdentityOptions`, all four `Validate*` flags `true`, and an `OnTokenValidated` handler that fails tokens whose user-ID claim is missing, empty or over 100 characters; register both options with `ValidateOnStart` and keep IdentityModel PII logging off (research R23, R35)
- [X] T027 [US1] Create `RequestIdentityMiddleware` in `src/Acme.Ticketing.Api/Security/RequestIdentityMiddleware.cs`: when `HttpContext.User` is authenticated, call `CurrentUser.Use` with the user-ID claim and the display-name claim (trimmed, cut to 200 chars, blank → `null`); never read headers, query, route, body or email claims (research R25, R26; data-model.md `AuditRecord.ActorId`, `AuditRecord.ActorName`)
- [X] T028 [US1] Create `AddApiAuthorization` in `src/Acme.Ticketing.Api/Security/AuthorizationSetup.cs` with `FallbackPolicy = RequireAuthenticatedUser()` (FR-101, research R27)
- [X] T029 [US1] Wire US1 into `src/Acme.Ticketing.Api/DependencyInjection.cs`: `AddApi` calls `AddApiAuthentication` and `AddApiAuthorization`; `UseApi` adds, after `UseRouting()`, `UseAuthentication()` → `RequestIdentityMiddleware` → (request body limit, timeouts as today) → `UseAuthorization()` in the order of plan.md "Key design notes", replacing the `// Feature 002` comment; map `/health/live` and `/health/ready` with `.AllowAnonymous()` (FR-101, FR-112)
- [X] T030 [P] [US1] Create `AuthorizationOperationFilter` in `src/Acme.Ticketing.Api/OpenApi/AuthorizationOperationFilter.cs` (adds the `Bearer` security requirement and 401/403 ProblemDetails responses to every operation without `[AllowAnonymous]`) and register it in `src/Acme.Ticketing.Api/OpenApi/SwaggerSetup.cs`, which also gets a Bearer scheme description and `persistAuthorization` in Development (research R34, FR-106)
- [X] T031 [US1] Add `Authentication:Schemes:Bearer:ValidAudiences = ["acme-ticketing-api"]` and the `Identity` defaults to `src/Acme.Ticketing.Api/appsettings.json`, and `ValidIssuer: dotnet-user-jwts` to `src/Acme.Ticketing.Api/appsettings.Development.json`; no signing key is committed (`contracts/configuration.md`, research R24, `CB-05`)
- [X] T032 [P] [US1] Update `src/Acme.Ticketing.Api/Acme.Ticketing.Api.http` with a `@token` variable and an `Authorization: Bearer {{token}}` header on every `/api/v1` request
- [X] T033 [P] [US1] Add a "Local credentials" section to `README.md`: the `dotnet user-jwts create` command per role from quickstart.md §1, pasting the token into Swagger's **Authorize**, and the claim names (FR-105, SC-108)

**Checkpoint**: All event operations need a token, the actor is the real user, tokens work locally. Tenant still comes from `Tenancy:DefaultTenantId`.

---

## Phase 4: User Story 2 - Each organizer sees and changes only its own data (Priority: P1)

**Goal**: The organizer comes only from the verified `tenant_id` claim, must be on the organizer list and active, and another organizer's data behaves as missing.

**Independent Test**: Users of organizers A and B create events and try to fetch, list, update and delete each other's, including by sending the other organizer's ID in headers, query and body (spec US2).

### Tests for User Story 2 ⚠️ write first, confirm they fail

- [X] T034 [P] [US2] Create `TenantIsolationTests` in `tests/Acme.Ticketing.IntegrationTests/Security/TenantIsolationTests.cs`: A's list and `totalCount` exclude B's events; GET/PUT/DELETE of B's event as A → 404 and B's row unchanged; creating as A with B's ID in an `X-Tenant-Id` header, a `tenantId` query value and a `tenantId` body field still stores A (US2-1 to US2-3, SC-101); no, repeated, empty or non-GUID `tenant_id`, an unknown organizer and suspended organizer C → 403 ProblemDetails with `Cache-Control: no-store` and nothing read or changed (US2-4, FR-125); suspending A via SQL makes A's next request 403 and reactivating restores 200 with A's data unchanged, without a restart (US2-5, FR-128)
- [X] T035 [P] [US2] Create `TenantContextTests` in `tests/Acme.Ticketing.UnitTests/Application/Identity/TenantContextTests.cs`: `HasTenant` false and `TenantId` throwing `TenantNotResolvedException` until `Use`; `Use` sets it; a second `Use` throws (data-model.md `ITenantContext.TenantId`, `ITenantContext.HasTenant`, `TenantContext`)
- [X] T036 [P] [US2] Extend `tests/Acme.Ticketing.IntegrationTests/Persistence/MigrationTests.cs`: migrate an empty database to `InitialCreate`, insert events for the default organizer and for one other tenant ID, migrate to the latest, and assert both organizers exist as `Active` (`Default organizer`, `Organizer <id>`), every event is kept and readable by a token for its organizer, and deleting a referenced organizer fails on the FK (US2-6, SC-109, FR-124; data-model.md "Organizer" migration rows)
- [X] T037 [P] [US2] Extend `tests/Acme.Ticketing.IntegrationTests/Persistence/DevDataSeederTests.cs`: Development/Testing seeding creates the second and suspended demo organizers with their fixed IDs, running twice creates no duplicates, sample events stay on the default organizer (`DAT-06`; data-model.md "Organizer" seed rows); in `tests/Acme.Ticketing.IntegrationTests/Configuration/StartupValidationTests.cs` replace the two `Tenancy:DefaultTenantId` cases with one asserting a leftover `Tenancy:DefaultTenantId` value is ignored (`contracts/configuration.md` "Removed")

### Implementation for User Story 2

- [X] T038 [US2] Add `bool HasTenant` to `src/Acme.Ticketing.Application/Abstractions/ITenantContext.cs`; create `TenantNotResolvedException` in `src/Acme.Ticketing.Application/Identity/TenantNotResolvedException.cs` and the scoped holder `TenantContext` with `Use(Guid)` in `src/Acme.Ticketing.Application/Identity/TenantContext.cs`; register it (as itself and as `ITenantContext`) in `src/Acme.Ticketing.Application/DependencyInjection.cs`; add `HasTenant` to the other `ITenantContext` implementations: `DesignTimeTenantContext` in `src/Acme.Ticketing.Infrastructure/Persistence/DesignTimeDbContextFactory.cs` and the test-only `FixedTenant` in `tests/Acme.Ticketing.IntegrationTests/Infrastructure/PostgresFixture.cs` (research R26)
- [X] T039 [US2] Delete `src/Acme.Ticketing.Infrastructure/Tenancy/ConfiguredTenantContext.cs` and `src/Acme.Ticketing.Infrastructure/Options/TenancyOptions.cs` with their registrations in `src/Acme.Ticketing.Infrastructure/DependencyInjection.cs`, and remove the `Tenancy` section from `src/Acme.Ticketing.Api/appsettings.json` (FR-124)
- [X] T040 [US2] Extend `src/Acme.Ticketing.Api/Security/RequestIdentityMiddleware.cs`: when authenticated and the tenant claim holds exactly one non-empty GUID, call `TenantContext.Use`; otherwise leave it unset (research R25, R26, FR-107)
- [X] T041 [P] [US2] Create `IOrganizerDirectory` (`IsActiveAsync(Guid, CancellationToken)`) in `src/Acme.Ticketing.Application/Abstractions/IOrganizerDirectory.cs` and `OrganizerDirectory` (primary-key read with `AsNoTracking`, uncached) in `src/Acme.Ticketing.Infrastructure/Persistence/Organizers/OrganizerDirectory.cs`; register it in `src/Acme.Ticketing.Infrastructure/DependencyInjection.cs` (research R27, R28; data-model.md `Organizer.Status`)
- [X] T042 [US2] Create `ActiveOrganizerRequirement` and its handler in `src/Acme.Ticketing.Api/Security/ActiveOrganizerRequirement.cs` (succeeds only when `ITenantContext.HasTenant` and `IsActiveAsync` with `HttpContext.RequestAborted`); add the requirement to the fallback policy in `src/Acme.Ticketing.Api/Security/AuthorizationSetup.cs` until US3 moves it into the permission policies (research R27, FR-109)
- [X] T043 [US2] Update `src/Acme.Ticketing.Infrastructure/Persistence/Seeding/DevDataSeeder.cs`: idempotently insert the two demo organizers with fixed IDs, and call `TenantContext.Use(default organizer)` in its own scope before seeding events (data-model.md "Organizer" seed rows, plan.md "Non-request work", `DAT-06`)
- [X] T044 [P] [US2] Create `docs/operations/organizers.md` with the SQL to add, rename, suspend and reactivate an organizer, noting that suspension applies on the next request and changes no data (FR-128, research R28)

**Checkpoint**: Two organizers are fully isolated; unknown or suspended organizers get 403; feature 001 events survive the migration.

---

## Phase 5: User Story 3 - Users can only do what their role allows (Priority: P2)

**Goal**: Each operation requires a named permission; roles from the credential map to permissions in one place; check order 401 → 403 → 404.

**Independent Test**: For each role, call every event operation and compare with the FR-110 table; the matrix test covers every endpoint (spec US3).

### Tests for User Story 3 ⚠️ write first, confirm they fail

- [X] T045 [P] [US3] Create `RolePermissionsTests` in `tests/Acme.Ticketing.UnitTests/Application/Identity/RolePermissionsTests.cs`: each role yields exactly its row of data-model.md "Identity model" table; several roles → union; unknown roles ignored; no recognised role → empty set
- [X] T046 [P] [US3] Create `RolePermissionTests` in `tests/Acme.Ticketing.IntegrationTests/Security/RolePermissionTests.cs`: walk `contracts/security-http.md` "Permissions per operation" for `organizer-admin`, `event-manager`, `door-staff` (US3-1 to US3-3); a `guest`-only token → 403 everywhere (US3-4); a `door-staff` PUT/DELETE on organizer B's event and on a non-existent ID both → 403, and a POST with an invalid body → 403, not 400 (US3-5, FR-112); refused writes change nothing
- [X] T047 [P] [US3] Create `AuthorizationMatrixTests` in `tests/Acme.Ticketing.IntegrationTests/Security/AuthorizationMatrixTests.cs`: enumerate `EndpointDataSource`; fail if any endpoint is neither `[AllowAnonymous]` nor bound to a permission policy, leaving out endpoints whose controller lives in the test assembly (`TestOnlyController`, `api/test/*`); for every protected operation a `[Theory]` asserts no token → 401, token without the permission → 403, and, for item routes, organizer B's token on organizer A's item → 404 (FR-113, SC-102, `TST-04`, research R36)
- [X] T048 [P] [US3] Extend `tests/Acme.Ticketing.IntegrationTests/OpenApi/SecurityOpenApiTests.cs`: each protected operation's description names its permission (`Requires permission: events:write`) (research R34)

### Implementation for User Story 3

- [X] T049 [P] [US3] Create `Permissions` in `src/Acme.Ticketing.Application/Identity/Permissions.cs`, `Roles` in `src/Acme.Ticketing.Application/Identity/Roles.cs` and `RolePermissions.For(IEnumerable<string>)` in `src/Acme.Ticketing.Application/Identity/RolePermissions.cs`, the only copy of the FR-110 table (data-model.md "Identity model", research R27)
- [X] T050 [US3] Create `PermissionRequirement` and its handler in `src/Acme.Ticketing.Api/Security/PermissionRequirement.cs` (succeeds when `RolePermissions.For(role claims)` contains the permission; role claim name from `IdentityOptions`) (research R27)
- [X] T051 [US3] Update `src/Acme.Ticketing.Api/Security/AuthorizationSetup.cs`: one policy per `Permissions` constant, named after it, each `RequireAuthenticatedUser()` + `PermissionRequirement` + `ActiveOrganizerRequirement`; return the fallback policy to `RequireAuthenticatedUser()` only (research R27, plan.md Constitution Check III)
- [X] T052 [US3] Add `[Authorize(Policy = Permissions.EventsRead)]` to the list and get actions and `[Authorize(Policy = Permissions.EventsWrite)]` to create, update and delete in `src/Acme.Ticketing.Api/Controllers/V1/EventsController.cs` (FR-111)
- [X] T053 [US3] Extend `src/Acme.Ticketing.Api/OpenApi/AuthorizationOperationFilter.cs` to append `Requires permission: <name>` to each operation's description from its policy (research R34)
- [X] T054 [P] [US3] Add the role and permission table from `contracts/security-http.md` to the "Local credentials" section of `README.md`

**Checkpoint**: Roles enforced; every endpoint is in the authorization matrix.

---

## Phase 6: User Story 4 - Every important change leaves a permanent record (Priority: P2)

**Goal**: Event create, update and delete each write one append-only audit record in the same transaction; organizer administrators list their own records.

**Independent Test**: Create, update and delete an event and check one matching record each; lose a version race and check no record; try to change records in storage; list as administrators of two organizers (spec US4).

### Tests for User Story 4 ⚠️ write first, confirm they fail

- [X] T055 [P] [US4] Create `AuditTrailTests` in `tests/Acme.Ticketing.IntegrationTests/Audit/AuditTrailTests.cs`: create, update and delete each produce exactly one record with the actor ID and display name, action, item type, item ID, time, `Succeeded`, the response's `X-Correlation-ID` and the caller's organizer (US4-1 to US4-3, SC-103); an update lists changed fields with old/new values in the API's text form and a no-op update has `changes = []` (spec edge case); a token without `name` stores `actor_name = null`; 401, 403, 404, 400 and a stale-version 409 write no record (US4-5); a lost update race and the delete-delete race leave only the winning record (US4-4, plan.md "Delete retry"; reuse the patterns in `tests/Acme.Ticketing.IntegrationTests/Events/UpdateConcurrencyTests.cs` and `DeleteConcurrencyTests.cs`); a forced storage failure after the record is prepared saves neither (US4-4) (data-model.md `AuditRecord.ActorId`, `AuditRecord.ActorName`, `AuditRecord.Action`, `AuditRecord.Changes`, `AuditChange.Field`, `AuditChange.OldValue`, `AuditChange.NewValue`)
- [X] T056 [P] [US4] Create `AuditAppendOnlyTests` in `tests/Acme.Ticketing.IntegrationTests/Audit/AuditAppendOnlyTests.cs`: on an ordinary session `UPDATE`, `DELETE` and `TRUNCATE` on `audit_records` each fail with `audit records are append-only` (SQLSTATE `P0001`); deleting an organizer that owns records fails on the FK; marking a tracked `AuditRecord` modified or deleted through the `DbContext` throws before SQL is sent (US4-6, SC-104, FR-116, research R30)
- [X] T057 [P] [US4] Create `ListAuditRecordsTests` in `tests/Acme.Ticketing.IntegrationTests/Audit/ListAuditRecordsTests.cs`: A's administrator sees only A's records, newest first with `id` tie-break, default page size 20, max 100, correct `meta`, a page beyond the last → empty `data` (US4-7, spec edge case); filters `itemType` + `itemId`, `actorId`, `action`, `occurredFrom` (inclusive) / `occurredTo` (exclusive) each return only matches (US4-8, SC-110); `sort`, an unknown parameter, `pageSize=101`, `occurredFrom >= occurredTo` and over-long strings → 400; records of a deleted event remain listed; listing writes no record; `event-manager` and `door-staff` → 403 (US4-9) (`contracts/audit-records-api.md`; data-model.md "Request validation")
- [X] T058 [P] [US4] Create `AuditRecordsOpenApiTests` in `tests/Acme.Ticketing.IntegrationTests/OpenApi/AuditRecordsOpenApiTests.cs`: `/api/v1/audit-records` has only `GET`, with its query parameters, the `Envelope` response schema and no `AuditRecord` domain schema or `tenantId` (FR-116, `API-08`); `POST`/`PUT`/`PATCH`/`DELETE` on the collection → 405 with `Allow: GET`, and any method on `/api/v1/audit-records/{id}` → 404 (`contracts/audit-records-api.md` "Other methods")
- [X] T059 [P] [US4] Create `AuditRecordServiceTests` in `tests/Acme.Ticketing.UnitTests/Application/Audit/AuditRecordServiceTests.cs`: `ListAsync` passes the query to `IAuditRecordReader`, maps records to `AuditRecordResponse` (actor, changes, outcome text) and computes paging like events

### Implementation for User Story 4

- [X] T060 [P] [US4] Create `IAuditable` (explicit `string AuditItemType`) in `src/Acme.Ticketing.Domain/Common/IAuditable.cs` and implement it explicitly on `src/Acme.Ticketing.Domain/Events/Event.cs` returning `"event"` (data-model.md "Changes to Event", research R29)
- [X] T061 [US4] Give `CorrelationContext` a generated UUID v7 default in `src/Acme.Ticketing.Api/Middleware/CorrelationContext.cs`, overwritten by `CorrelationIdMiddleware` for HTTP requests (data-model.md `AuditRecord.CorrelationId`, research R29)
- [X] T062 [US4] Create `AuditTrailInterceptor` in `src/Acme.Ticketing.Infrastructure/Persistence/Interceptors/AuditTrailInterceptor.cs` per research R29: one `AuditRecord.Create` per `Added` / `Modified` / `Deleted` `IAuditable` entry with actor from `ICurrentUser`, time from `TimeProvider`, correlation ID from `ICorrelationContext`; field diffs exclude persistence-managed fields and use camelCase API names and the API text form; throw if any tracked `AuditRecord` is `Modified` or `Deleted`. Register it **first** in `src/Acme.Ticketing.Infrastructure/DependencyInjection.cs` and update the interceptor-order comment (data-model.md `AuditRecord.ActorId`, `AuditRecord.ActorName`, `AuditRecord.Action`, `AuditRecord.ItemType`, `AuditRecord.ItemId`, `AuditRecord.OccurredAt`, `AuditRecord.CorrelationId`, `AuditRecord.Changes`, `AuditChange.Field`, `AuditChange.OldValue`, `AuditChange.NewValue`)
- [X] T063 [P] [US4] Create `ListAuditRecordsQuery` in `src/Acme.Ticketing.Application/Audit/ListAuditRecordsQuery.cs`, `AuditRecordResponse` / `AuditActorResponse` / `AuditChangeResponse` in `src/Acme.Ticketing.Application/Audit/AuditRecordModels.cs` (no `TenantId`) and the Mapperly `AuditRecordMapper` in `src/Acme.Ticketing.Application/Audit/AuditRecordMapper.cs` (data-model.md "Application abstractions" `ListAuditRecordsQuery`, `AuditRecordResponse`; `API-08`)
- [X] T064 [US4] Create `IAuditRecordReader` (read-only `SearchAsync`) in `src/Acme.Ticketing.Application/Audit/IAuditRecordReader.cs` and `IAuditRecordService` / `AuditRecordService.ListAsync` in `src/Acme.Ticketing.Application/Audit/AuditRecordService.cs`; register the service in `src/Acme.Ticketing.Application/DependencyInjection.cs` (data-model.md `IAuditRecordReader`, `IAuditRecordService`)
- [X] T065 [US4] Create `AuditRecordReader` in `src/Acme.Ticketing.Infrastructure/Persistence/Repositories/AuditRecordReader.cs`: `AsNoTracking`, tenant filter applied, exact-match filters, `occurredAt` range, order `occurred_at desc, id desc`, long paging offset and skipped item query past the last page as in `EventRepository`; register it in `src/Acme.Ticketing.Infrastructure/DependencyInjection.cs` (research R31)
- [X] T066 [P] [US4] Create `ListAuditRecordsRequest` and its FluentValidation validator in `src/Acme.Ticketing.Api/Contracts/AuditRecords/ListAuditRecordsRequest.cs`, and the Mapperly `AuditRecordsApiMapper` in `src/Acme.Ticketing.Api/Mapping/AuditRecordsApiMapper.cs` (data-model.md "Request validation" `ListAuditRecordsRequest.page`, `.pageSize`, `.itemType`, `.itemId`, `.actorId`, `.action`, `.occurredFrom`, `.occurredTo`; `API-04`)
- [X] T067 [US4] Create `AuditRecordsController` in `src/Acme.Ticketing.Api/Controllers/V1/AuditRecordsController.cs`: `GET /api/v1/audit-records` with `[Authorize(Policy = Permissions.AuditRead)]`, `[AllowedQueryParameters(...)]` for the eight parameters in `contracts/audit-records-api.md`, strict timestamp binding, paged envelope response (FR-127, `API-09`)

**Checkpoint**: Every event change is audited in its own transaction; records can't be changed; administrators can search them.

---

## Phase 7: User Story 5 - The service protects itself from overuse (Priority: P3)

**Goal**: Per-user and per-address fixed-window limits from configuration, 429 with `Retry-After`, health exempt.

**Independent Test**: Exceed the limit as one user while a second user still succeeds; repeat anonymously from one address (spec US5).

### Tests for User Story 5 ⚠️ write first, confirm they fail

- [X] T068 [P] [US5] Create `RateLimitingTests` in `tests/Acme.Ticketing.IntegrationTests/Security/RateLimitingTests.cs` with its own `ApiFactory` (small limits): user X over the limit → 429 ProblemDetails with `Retry-After` seconds, `detail` naming them, `traceId`, `correlationId`, `Cache-Control: no-store` (US5-1, SC-105, FR-125); user Y of the same and of another organizer unaffected (US5-2); anonymous and rejected-token requests from one address (via `ApiFactory.TestRemoteIpHeader`) share the anonymous limit and get 429, not 401, while another address is unaffected (US5-3); health live/ready called past every limit always 200 (US5-4); a 429 write creates no audit record and no event (FR-120)
- [X] T069 [P] [US5] Extend `StartupValidationTests` in `tests/Acme.Ticketing.IntegrationTests/Configuration/StartupValidationTests.cs` with out-of-range cases for each key in `contracts/configuration.md` "Rate limiting" (US5-5, `CB-04`)
- [X] T070 [P] [US5] Extend `tests/Acme.Ticketing.IntegrationTests/OpenApi/SecurityOpenApiTests.cs`: every `/api/v1` operation documents a 429 ProblemDetails response

### Implementation for User Story 5

- [X] T071 [P] [US5] Create `RateLimitingOptions` with validator in `src/Acme.Ticketing.Api/Security/RateLimitingOptions.cs` (`contracts/configuration.md` "Rate limiting")
- [X] T072 [US5] Create `AddApiRateLimiting` in `src/Acme.Ticketing.Api/Security/RateLimitingSetup.cs`: a global partitioned fixed-window limiter keyed `user:<id>` for authenticated users, otherwise `ip:<remote address>` (`ip:unknown`), `QueueLimit = 0`, and `OnRejected` writing 429, `Retry-After` and ProblemDetails through `IProblemDetailsService` (research R32, `contracts/security-http.md` "Rate limiting")
- [X] T073 [US5] Wire it in `src/Acme.Ticketing.Api/DependencyInjection.cs`: `AddApiRateLimiting` in `AddApi`; `UseRateLimiter()` after `RequestIdentityMiddleware` and before `UseAuthorization()`; `.DisableRateLimiting()` on both health endpoints (FR-121, plan.md "Key design notes")
- [X] T074 [P] [US5] Add 429 to `src/Acme.Ticketing.Api/OpenApi/ProblemDetailsOperationFilter.cs` (research R34)
- [X] T075 [US5] Add the `RateLimiting` defaults to `src/Acme.Ticketing.Api/appsettings.json`, and set very high limits in `tests/Acme.Ticketing.IntegrationTests/Infrastructure/ApiFactory.cs` so other tests never hit them (research R32)

**Checkpoint**: Overuse is refused per user or address; health is never limited.

---

## Phase 8: User Story 6 - Only approved websites can call the service from a browser (Priority: P3)

**Goal**: CORS allows only configured origins; "any origin with credentials" fails startup.

**Independent Test**: Send preflight and actual cross-site requests from a listed and an unlisted origin (spec US6).

### Tests for User Story 6 ⚠️ write first, confirm they fail

- [X] T076 [P] [US6] Create `CorsTests` in `tests/Acme.Ticketing.IntegrationTests/Security/CorsTests.cs` with its own `ApiFactory` per configuration: listed origin preflight and actual request carry the headers in `contracts/security-http.md` "Cross-site browser access" (US6-1); unlisted origin gets no `Access-Control-*` headers, its preflight is not a 401, not rate limited and not logged as an error (US6-2, spec edge case, SC-106); empty list permits no origin (US6-3); `Access-Control-Allow-Credentials` only with `Cors:AllowCredentials=true`
- [X] T077 [P] [US6] Extend `StartupValidationTests` in `tests/Acme.Ticketing.IntegrationTests/Configuration/StartupValidationTests.cs`: `*` with `AllowCredentials=true` fails naming `Cors:AllowedOrigins` and `Cors:AllowCredentials` (US6-4, FR-123); origins with a path, query, trailing slash or non-http scheme fail; `PreflightMaxAgeSeconds` out of range fails (`contracts/configuration.md` "CORS")

### Implementation for User Story 6

- [X] T078 [P] [US6] Create `CorsOptions` with validator in `src/Acme.Ticketing.Api/Security/CorsOptions.cs` (`contracts/configuration.md` "CORS")
- [X] T079 [US6] Create `AddApiCors` in `src/Acme.Ticketing.Api/Security/CorsSetup.cs`: one default policy with the methods, request headers, exposed headers and max age from research R33
- [X] T080 [US6] Wire it in `src/Acme.Ticketing.Api/DependencyInjection.cs`: `AddApiCors` in `AddApi`; `UseCors()` after `UseRouting()` and before `UseAuthentication()`; add the `Cors` defaults to `src/Acme.Ticketing.Api/appsettings.json` (research R33)

**Checkpoint**: All six stories complete.

---

## Phase 9: Polish & Cross-Cutting Concerns

**Purpose**: Performance, documentation, compliance evidence and the full quickstart run.

- [X] T081 [P] Update `tests/Acme.Ticketing.IntegrationTests/Performance/EventsPerformanceTests.cs` to send a token (SC-107) and create `tests/Acme.Ticketing.IntegrationTests/Performance/AuditRecordsPerformanceTests.cs` seeding 10 000 audit records and measuring p95 of unfiltered and filtered list requests (SC-110); both `Category=Performance`
- [X] T082 [P] Create ADRs `docs/adr/0011-jwt-bearer-from-settings-and-local-tokens.md`, `docs/adr/0012-tenant-from-claims-permission-policies-organizers.md`, `docs/adr/0013-audit-trail-interceptor-and-append-only-triggers.md`, `docs/adr/0014-rate-limiting-and-cors.md`, each with context, decision, alternatives and consequences from research R23–R25, R26–R28, R29–R30, R32–R33 (`DEL-05`)
- [X] T083 [P] Update `docs/architecture.md`: CORS, authentication, request identity, rate limiter and authorization in the request-flow diagram; the audit write path and interceptor order; the non-request tenant pattern; Phase 2 seams (`IOrganizerDirectory` cache, limiter partition key, `SEC-03` handler) (plan.md "Key design notes")
- [X] T084 [P] Update `README.md` configuration section with every key from `contracts/configuration.md`, the removed `Tenancy:DefaultTenantId`, the advice against `*` origins, and the link to `docs/operations/organizers.md`
- [X] T085 Update `docs/compliance-report.md`: `SEC-01`, `SEC-02`, `SEC-07`, `TST-04`, `API-11`, `API-12` to Pass and `SEC-06`, `TST-03`, `API-03`, `API-06` from Partial to Pass, each with implementing files and covering tests; update test counts and coverage; remove the 001 notes that endpoints are anonymous and the tenant is configured (plan.md "Checklist items delivered", `OPS-04`)
- [X] T086 Run quickstart.md §10: `dotnet restore --locked-mode`, `dotnet format --verify-no-changes`, `dotnet build -c Release` (0 warnings), `dotnet test` with coverage (CI filter) and the coverage report (Domain + Application ≥ 80 %), `has-pending-model-changes` clean, the architecture tests, and `--filter "Category=Performance"` with the SC-107 and SC-110 p95 results recorded in `docs/compliance-report.md`; fix anything that fails
- [X] T087 Run quickstart.md §1–§9 by hand against a local Development instance (time §1 against SC-108's 10 minutes), confirm every expected result, and record the outcome in `docs/compliance-report.md`

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: none.
- **Foundational (Phase 2)**: depends on Setup; blocks every story. Inside it: T005 before T006; T006–T008 before T009–T011; T012 after T009–T011; T014–T016 after T012 and T013; T017 last.
- **US1 (Phase 3)**: depends on Foundational.
- **US2 (Phase 4)**: depends on US1 (the tenant comes from the claims of an authenticated request, and `RequestIdentityMiddleware` and `AuthorizationSetup` exist).
- **US3 (Phase 5)**: depends on US2 (permission policies include `ActiveOrganizerRequirement`, and the 404 case needs claim-based tenants).
- **US4 (Phase 6)**: the audit write path (T060–T062) needs only US1 (real actor); the list endpoint (T063–T067) and its tests need US3 (`audit:read` policy). T055's 403 case needs US3.
- **US5 (Phase 7)**: depends on US1 (per-user partitions). Its "no audit record on 429" assertion needs US4's write path.
- **US6 (Phase 8)**: depends on Foundational only; its "preflight not a 401" check is meaningful once US1 lands.
- **Polish (Phase 9)**: depends on all stories.

### User Story Dependency Graph

```text
Setup → Foundational ─┬─► US1 (P1) ─► US2 (P1) ─► US3 (P2) ─► US4 list (P2)
                      │       │                                   ▲
                      │       ├─► US4 write path (P2) ────────────┘
                      │       └─► US5 (P3)
                      └─► US6 (P3)
                         all ─► Polish
```

### Within Each User Story

- Tests first; confirm they fail.
- Domain → Application → Infrastructure → Api, then settings and docs.
- Shared files are edited in sequence: `src/Acme.Ticketing.Api/DependencyInjection.cs`, `src/Acme.Ticketing.Api/Security/AuthorizationSetup.cs`, `src/Acme.Ticketing.Api/Security/RequestIdentityMiddleware.cs`, `src/Acme.Ticketing.Api/appsettings.json`, the three layer `DependencyInjection.cs` files, `StartupValidationTests.cs`, `SecurityOpenApiTests.cs`, `ApiFactory.cs` and `README.md` are touched by several stories, so those tasks are not [P] against each other.

### Parallel Opportunities

- Foundational: T002–T004 tests together; T006 and T007 together; T009 and T010 together.
- US1: T018–T022 tests together; T024, T025 together; T030, T032, T033 alongside the wiring tasks.
- US2: T034–T037 tests together; T041 and T044 alongside T038–T040.
- US3: T045–T048 tests together; T049 and T054 together.
- US4: T055–T059 tests together; T060, T063, T066 together.
- US5 and US6 can be developed in parallel by different developers after US1, serialising edits to `DependencyInjection.cs`, `appsettings.json` and `StartupValidationTests.cs`.
- Polish: T081–T084 together.

---

## Parallel Example: User Story 4

```bash
# Tests first, all at once:
Task: "AuditTrailTests in tests/Acme.Ticketing.IntegrationTests/Audit/AuditTrailTests.cs"
Task: "AuditAppendOnlyTests in tests/Acme.Ticketing.IntegrationTests/Audit/AuditAppendOnlyTests.cs"
Task: "ListAuditRecordsTests in tests/Acme.Ticketing.IntegrationTests/Audit/ListAuditRecordsTests.cs"
Task: "AuditRecordsOpenApiTests in tests/Acme.Ticketing.IntegrationTests/OpenApi/AuditRecordsOpenApiTests.cs"
Task: "AuditRecordServiceTests in tests/Acme.Ticketing.UnitTests/Application/Audit/AuditRecordServiceTests.cs"

# Then, in parallel:
Task: "IAuditable + Event in src/Acme.Ticketing.Domain/"
Task: "ListAuditRecordsQuery, AuditRecordModels, AuditRecordMapper in src/Acme.Ticketing.Application/Audit/"
Task: "ListAuditRecordsRequest + validator, AuditRecordsApiMapper in src/Acme.Ticketing.Api/"
```

## Parallel Example: User Story 1

```bash
Task: "AuthenticationTests in tests/Acme.Ticketing.IntegrationTests/Security/AuthenticationTests.cs"
Task: "LoggingTests additions in tests/Acme.Ticketing.IntegrationTests/Observability/LoggingTests.cs"
Task: "StartupValidationTests auth cases"
Task: "SecurityOpenApiTests in tests/Acme.Ticketing.IntegrationTests/OpenApi/SecurityOpenApiTests.cs"
Task: "CurrentUserTests in tests/Acme.Ticketing.UnitTests/Application/Identity/CurrentUserTests.cs"
```

---

## Implementation Strategy

### MVP First (US1 + US2)

1. Phase 1 Setup, then Phase 2 Foundational (feature 001 suite green on the new schema).
2. Phase 3 (US1): tokens required, real actor. **Validate** with quickstart.md §1–§2.
3. Phase 4 (US2): claim-based tenant, organizer list, suspension. **Validate** with quickstart.md §3 and §9.
4. Stop and review: the service is now safe to expose to more than one organizer.

### Incremental Delivery

1. US3 (roles, matrix test) → US4 (audit trail and list) → US5 (rate limiting) → US6 (CORS), validating each story's Independent Test and quickstart section before the next.
2. Update `docs/compliance-report.md` as each checklist item's "How to verify" step passes, not only in Polish.
3. Polish: ADRs, architecture doc, README, performance, the full quickstart run.

### Notes

- [P] = different files, no dependency on an incomplete task.
- Commit in meaningful units using the CLAUDE.md commit format (for example one commit per completed story).
- No Phase 2/3 deferred code (cache, service-to-service auth, shared rate-limit store, retention job) belongs in this feature (plan.md Constitution Check "Phase 2 / 3 deferrals").
- `IAuditTrail.Record(...)` for non-CRUD actions is not built here (research R29); later features add it.

---

## Phase 10: Convergence

- [X] T088 Add to `tests/Acme.Ticketing.IntegrationTests/Observability/LoggingTests.cs`: a 403 (a `door-staff` POST to `/api/v1/events`) and a 429 (own `ApiFactory` with a permit limit of 1) are each logged exactly once at Warning with their correlation ID, and the output contains no token text or claim values; today only the 401 case is asserted per spec edge case "fails authentication or authorization … logged once without the credential's content" and FR-125 (partial)
- [X] T089 Correct the `DEL-01` row of `docs/compliance-report.md`: replace "quickstart walkthrough not yet run by hand (see above)" with a reference to the "Quickstart walkthrough (T087)" results recorded in the same report per `OPS-04` / T087 (partial)

---

## Phase 11: Convergence

- [X] T090 Record the GitHub Actions result for feature 002 in `docs/compliance-report.md`. The header note (line 10) still says "Feature 002 has not been pushed yet, so its CI run is still to be recorded", and the "Verification results" CI row is still the 001 run on `89dd9ed`, but `3252496` (the feature 002 implementation) is now on `origin/main`. Review the `ci` run for the latest pushed `main` commit (`build-test`, `security`, `image`): if they passed, replace the note and the CI row with that commit and run ID, and change the `TST-02` evidence from "93.5 % locally (002); 001 CI coverage gate passed" to the 002 CI gate result, and confirm that `CB-06`, `CB-07`, `SEC-08`, `TST-02` and `DEL-02` stay **Pass**; if any job failed, record the failure and fix it. Push `c03fca6` first if the latest run should cover T088/T089, per OPS-04, constitution VII (`docs/compliance-report.md` kept current), plan.md "Checklist items delivered" (partial)
