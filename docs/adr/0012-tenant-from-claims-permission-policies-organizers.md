# 0012. Tenant from claims, permission policies and the organizer list

- Status: Accepted
- Date: 2026-12-01
- Feature: 002-tenancy-auth-audit
- Related: R26, R27, R28, R36; I02, I04, SEC-02, SEC-06, TST-04, D04; FR-107–FR-113, FR-124, FR-128; amends [0005](0005-named-query-filters-for-tenant-and-soft-delete.md)

## Context

[0005](0005-named-query-filters-for-tenant-and-soft-delete.md) scoped every query by `ITenantContext`
but read the tenant from a setting. Feature 002 must take the organizer only from the verified
credential (FR-107), refuse unknown or suspended organizers (FR-109) with suspension effective on the
next request (FR-128), and decide what each user may do from their roles (`I02`: permission-based).
Background work (feature 005) needs the same tenant scoping without an HTTP request.

## Decision

- **Holders.** Application has two scoped, plain-C# holders: `TenantContext : ITenantContext` with
  `Use(Guid)` and `HasTenant`, and `CurrentUser : ICurrentUser` with `Use(userId, displayName)`. Each is
  set once per scope; a second `Use` throws. Reading `TenantId` before it is set throws
  `TenantNotResolvedException`, so a query can never run unscoped: it fails closed.
- **Request identity.** `RequestIdentityMiddleware` runs right after authentication and copies the
  validated `sub`, `name` and `tenant_id` claims into the holders. A tenant claim is used only when it
  holds exactly one non-empty GUID. Headers, query, route and body are never read.
- **Non-request work** creates a scope per organizer and calls `TenantContext.Use(organizerId)` first.
  The development seeder does this now; workers in 005 follow it.
- **Permissions.** `Permissions` (`events:read`, `events:write`, `audit:read`), `Roles`
  (`organizer-admin`, `event-manager`, `door-staff`) and `RolePermissions.For(roles)`, the only copy of
  the role table, live in Application. Several roles give the union; unknown roles are ignored.
- **Policies.** The fallback policy requires an authenticated user. One policy per permission, named
  after it, requires an authenticated user, `PermissionRequirement` and `ActiveOrganizerRequirement`.
  Controllers use `[Authorize(Policy = Permissions.X)]` per action; health endpoints `.AllowAnonymous()`.
- **Organizer list.** `Organizer : Entity` (table `organizers`, `Active` / `Suspended`) is the tenant.
  Its ID equals the `tenant_id` claim, so it is assigned, not generated (the one `D04` deviation, in
  plan.md Complexity Tracking). `IOrganizerDirectory.IsActiveAsync` reads it by primary key, untracked
  and uncached. Operators manage it with SQL ([operations/organizers.md](../operations/organizers.md)).
- **Migration.** `AddOrganizersAndAuditTrail` inserts the 001 default organizer and one organizer per
  other `events.tenant_id`, then adds `fk_events_organizers_tenant_id` (`ON DELETE RESTRICT`).
  `Tenancy:DefaultTenantId` is removed; a leftover value is ignored.
- **Check order** (FR-112): no or invalid credential → 401; over the rate limit → 429 ([0014](0014-rate-limiting-and-cors.md));
  missing permission or unknown/suspended organizer → 403, decided before model binding, so no 400 leaks
  validation rules; another organizer's item → 404 through the tenant filter.
- **Matrix test.** `AuthorizationMatrixTests` enumerates `EndpointDataSource` and fails if an endpoint is
  neither public on purpose nor bound to one permission policy, or is missing from its table; every row
  is checked for 401, 403 and (item routes) 404.

## Alternatives considered

- `ITenantContext` reading `IHttpContextAccessor`: does not work in hosted services and hides an HTTP
  dependency in Infrastructure.
- Resolving the tenant inside an authorization handler: side effects in authorization, and the rate
  limiter, which runs earlier, would not see the user.
- Finbuckle.MultiTenant: built for host/route/header strategies and per-tenant options this product
  doesn't need.
- `[Authorize(Roles = ...)]`: scatters the role table across controllers; `I02` chose permissions.
- A claims transformation adding permission claims: runs on every request, also anonymous ones, and
  hides the mapping in a second place.
- A generated v7 organizer ID plus an external tenant column: two keys for one tenant and a lookup per
  request.
- 404 for an unknown organizer: the organizer is the caller's own, so 403 discloses nothing.

## Consequences

Positive:

- Domain, `EventService`, repositories and the 001 filters are unchanged; only DI registrations moved.
- A missing tenant is an exception that tests notice, never a silent leak or an empty list.
- New endpoints are forced into the authorization matrix.
- Service-to-service clients (`SEC-03`, Phase 2) need only another handler that maps scopes to the same
  permissions.

Negative / trade-offs:

- Every organizer request reads `organizers` once; a cached decorator of `IOrganizerDirectory` is the
  Phase 2 seam (`INT-04`) and must be invalidated on suspension.
- An anonymous request to an unknown route gets 401, not 404: the fallback policy applies before
  routing outcomes are revealed.
- Organizer management is SQL only until a management feature exists.

## Implementation

- [TenantContext.cs](../../backend/src/Acme.Ticketing.Application/Identity/TenantContext.cs), [CurrentUser.cs](../../backend/src/Acme.Ticketing.Application/Identity/CurrentUser.cs), [TenantNotResolvedException.cs](../../backend/src/Acme.Ticketing.Application/Identity/TenantNotResolvedException.cs)
- [Permissions.cs](../../backend/src/Acme.Ticketing.Application/Identity/Permissions.cs), [Roles.cs](../../backend/src/Acme.Ticketing.Application/Identity/Roles.cs), [RolePermissions.cs](../../backend/src/Acme.Ticketing.Application/Identity/RolePermissions.cs)
- [RequestIdentityMiddleware.cs](../../backend/src/Acme.Ticketing.Api/Security/RequestIdentityMiddleware.cs)
- [AuthorizationSetup.cs](../../backend/src/Acme.Ticketing.Api/Security/AuthorizationSetup.cs), [PermissionRequirement.cs](../../backend/src/Acme.Ticketing.Api/Security/PermissionRequirement.cs), [ActiveOrganizerRequirement.cs](../../backend/src/Acme.Ticketing.Api/Security/ActiveOrganizerRequirement.cs)
- [Organizer.cs](../../backend/src/Acme.Ticketing.Domain/Organizers/Organizer.cs), [OrganizerConfiguration.cs](../../backend/src/Acme.Ticketing.Infrastructure/Persistence/Configurations/OrganizerConfiguration.cs), [OrganizerDirectory.cs](../../backend/src/Acme.Ticketing.Infrastructure/Persistence/Organizers/OrganizerDirectory.cs)
- [AddOrganizersAndAuditTrail migration](../../backend/src/Acme.Ticketing.Infrastructure/Persistence/Migrations/20261130182955_AddOrganizersAndAuditTrail.cs)
- [DevDataSeeder.cs](../../backend/src/Acme.Ticketing.Infrastructure/Persistence/Seeding/DevDataSeeder.cs)
- [TenantIsolationTests.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/Security/TenantIsolationTests.cs), [RolePermissionTests.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/Security/RolePermissionTests.cs), [AuthorizationMatrixTests.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/Security/AuthorizationMatrixTests.cs), [MigrationTests.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/Persistence/MigrationTests.cs)
