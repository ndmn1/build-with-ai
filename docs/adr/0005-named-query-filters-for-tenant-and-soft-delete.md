# 0005. Named query filters for tenant isolation and soft delete

- Status: Accepted; tenant source amended by [0012](0012-tenant-from-claims-permission-policies-organizers.md) (feature 002)
- Date: 2026-11-29
- Feature: 001-foundation-events-crud
- Related: R8; I04, D05, SEC-06; FR-022, FR-023, FR-040; constitution principle II

## Context

Acme.Ticketing is multi-tenant with a shared database and a `TenantId` column (constitution II, `I04`).
Every query must be scoped to the current organizer (`SEC-06`), and the tenant must never come from
the request (FR-022). Events are soft-deleted (`D05`): the row stays, with when and by whom it was
deleted, and deleted rows are hidden from every read.

Authentication arrives in feature 002. Until then, 001 runs for one configured organizer and a system
actor, and 002 must be able to switch to token claims without changing Domain, service or controller
code (FR-040).

## Decision

- Domain marker interfaces: `ITenantOwned` (`TenantId`) and `ISoftDeletable` (`IsDeleted`,
  `DeletedAt`, `DeletedBy`). `Event` implements both. Only persistence writes these members.
- `TicketingDbContext` adds two **named** query filters (EF Core 10) to every matching entity type:
  - `Tenant`: `TenantId == tenantContext.TenantId`, read per query from the scoped context;
  - `SoftDelete`: `!IsDeleted`.
- Interceptors, registered in this order in `AddInfrastructure`:
  1. `SoftDeleteInterceptor` turns `EntityState.Deleted` into an update that sets the three deletion
     fields for any `ISoftDeletable`;
  2. `TenantStampingInterceptor` stamps `TenantId` on insert and keeps it unchanged on update;
  3. `AuditVersionInterceptor` sets audit fields and the version ([0004](0004-body-version-optimistic-concurrency.md)).
- The tenant comes from `ITenantContext` and the actor from `ICurrentUser` (Application abstractions).
  In 001, `ConfiguredTenantContext` returns the validated `Tenancy:DefaultTenantId`, and
  `SystemCurrentUser` returns `"system"`.
- The column is named `tenant_id` from the start, and list indexes lead with it
  (`(tenant_id, starts_at, id)`, `(tenant_id, created_at, id)`).
- Another organizer's event, or a deleted one, is simply not found: 404, never 403 (FR-023).

## Alternatives considered

- An `OrganizerId` column renamed to `TenantId` in 002: needs a migration and touches every query.
- One combined filter for tenant and soft delete: cannot bypass soft delete without also bypassing
  tenancy.

## Consequences

Positive:

- Isolation is automatic for every LINQ query on a tenant-owned entity; a developer cannot forget it.
- A reviewed case can disable one filter by name, for example `IgnoreQueryFilters(["SoftDelete"])`,
  and keep tenant scoping.
- `Repository<T>.Remove` and the service code are the same as for a hard delete.

Negative / trade-offs:

- `IgnoreQueryFilters()` with no names drops **both** filters. The dev seeder does this on purpose
  (seed IDs are unique across organizers); any other use needs review.
- `ExecuteUpdate`, `ExecuteDelete` and raw SQL bypass the interceptors. An `ExecuteDelete` on an
  `ISoftDeletable` entity is a real delete, and a raw SQL insert gets no tenant stamp.
- Soft-deleted rows stay in the table and in its indexes; there is no purge job yet.
- Until 002, the tenant and actor are fixed values; endpoints are anonymous (plan Complexity Tracking).

For later features:

- Feature 002 did this: scoped `TenantContext` / `CurrentUser` holders in Application, set from the
  validated claims, replaced `ConfiguredTenantContext` and `SystemCurrentUser`; the default organizer
  became a row of the new `organizers` table ([0012](0012-tenant-from-claims-permission-policies-organizers.md)).
  The column needed no data migration. An audit-trail interceptor now runs before the three above
  ([0013](0013-audit-trail-interceptor-and-append-only-triggers.md)).
- New tenant-owned entities implement `ITenantOwned` (and `ISoftDeletable` if required) and get the
  filters and stamping with no extra code. Cache keys, file paths and background jobs must also be
  tenant-scoped (CLAUDE.md cross-cutting rules), which the filters do not cover.

## Implementation

- [ITenantOwned.cs](../../backend/src/Acme.Ticketing.Domain/Common/ITenantOwned.cs)
- [ISoftDeletable.cs](../../backend/src/Acme.Ticketing.Domain/Common/ISoftDeletable.cs)
- [Event.cs](../../backend/src/Acme.Ticketing.Domain/Events/Event.cs)
- [TicketingDbContext.cs](../../backend/src/Acme.Ticketing.Infrastructure/Persistence/TicketingDbContext.cs)
- [SoftDeleteInterceptor.cs](../../backend/src/Acme.Ticketing.Infrastructure/Persistence/Interceptors/SoftDeleteInterceptor.cs)
- [TenantStampingInterceptor.cs](../../backend/src/Acme.Ticketing.Infrastructure/Persistence/Interceptors/TenantStampingInterceptor.cs)
- [Infrastructure DependencyInjection.cs](../../backend/src/Acme.Ticketing.Infrastructure/DependencyInjection.cs) (interceptor order, tenant and user registrations)
- [ITenantContext.cs](../../backend/src/Acme.Ticketing.Application/Abstractions/ITenantContext.cs)
- [ICurrentUser.cs](../../backend/src/Acme.Ticketing.Application/Abstractions/ICurrentUser.cs)
- [TenantContext.cs](../../backend/src/Acme.Ticketing.Application/Identity/TenantContext.cs) and [CurrentUser.cs](../../backend/src/Acme.Ticketing.Application/Identity/CurrentUser.cs) (feature 002; replaced `ConfiguredTenantContext`, `SystemCurrentUser` and `TenancyOptions`)
- [EventConfiguration.cs](../../backend/src/Acme.Ticketing.Infrastructure/Persistence/Configurations/EventConfiguration.cs)
- [DevDataSeeder.cs](../../backend/src/Acme.Ticketing.Infrastructure/Persistence/Seeding/DevDataSeeder.cs)
- [GetEventTests.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/Events/GetEventTests.cs)
- [DeleteEventTests.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/Events/DeleteEventTests.cs)
