# 0013. Audit trail by SaveChanges interceptor, append-only by database triggers

- Status: Accepted
- Date: 2026-12-01
- Feature: 002-tenancy-auth-audit
- Related: R29, R30, R31; SEC04, SEC-07, DAT-02, DAT-03, OBS-02; FR-114–FR-118, FR-127, SC-103, SC-104, SC-110

## Context

Every important change must leave a permanent record of who did what to which item, when and with what
outcome, written in the same transaction as the change (`SEC-07`, FR-115). Records must be protected
"by the storage rules, not only by the absence of an operation" (FR-116), and organizer administrators
must be able to search their own records (FR-127). Later features add more audited resources and
actions that are not plain CRUD (refunds, price changes).

## Decision

- Domain marker `IAuditable` with an explicitly implemented `AuditItemType` (`Event` → `"event"`), so it
  is neither mapped nor in the API.
- `AuditRecord : Entity, ITenantOwned` (table `audit_records`): actor ID and display name, action
  (`<type>.created|updated|deleted`), item type, item ID, time, outcome (`Succeeded`), correlation ID and
  `changes` (`jsonb`, `[{field, oldValue, newValue}]`). Private setters; created only by
  `AuditRecord.Create`.
- `AuditTrailInterceptor` (a `SaveChangesInterceptor`) is registered **first**, while a delete is still
  a delete. For each `Added`, `Modified` or `Deleted` `IAuditable` entry it adds one record to the same
  save. Updates list every changed user-editable field (camelCase API names; timestamps as
  `yyyy-MM-ddTHH:mm:ss.ffffffZ`); persistence-managed fields are excluded and an update that changes
  nothing gets `[]`. The actor comes from `ICurrentUser`, the time from `TimeProvider`, the correlation ID
  from `ICorrelationContext` (a generated UUID v7 outside requests). Tenant, version and created/updated
  stamps come from the existing interceptors, which run after it.
- The interceptor throws before any SQL if a tracked `AuditRecord` is `Modified` or `Deleted`.
- The migration adds, inside an `ActiveProvider` check for PostgreSQL, a function
  `audit_records_block_change()` and triggers `BEFORE UPDATE OR DELETE ... FOR EACH ROW` and
  `BEFORE TRUNCATE ... FOR EACH STATEMENT` that raise `audit records are append-only` (`P0001`), for
  every role including the owner. `fk_audit_records_organizers_tenant_id` is `ON DELETE RESTRICT`.
- The read side is `IAuditRecordReader` (no write members) behind `GET /api/v1/audit-records`
  (`audit:read`): offset paging 20/100, fixed order `occurredAt` desc then `id` desc, exact filters
  (`itemType`, `itemId`, `actorId`, `action`), `occurredFrom` inclusive / `occurredTo` exclusive, three
  indexes that lead with `tenant_id`.
- Integration tests reset the database with Respawn on a connection that first sets
  `session_replication_role = replica`, which turns user triggers off for that session only and needs
  a superuser. Nothing in `src/` does this.
- Not built yet: `IAuditTrail.Record(...)` for actions that are not create/update/delete; later features
  add it on top of `AuditRecord.Create` and the same unit of work.

## Alternatives considered

- Explicit `audit.Record(...)` calls in each service method: easy to forget and duplicates the diff code.
- A database trigger that writes audit rows: can't see the actor, display name or correlation ID without
  session variables, and is provider-specific logic.
- Writing records after commit or through a queue: breaks "same transaction".
- `REVOKE UPDATE, DELETE` from the application role only: the owner keeps the rights, and local
  development connects as owner.
- A separate audit store: a second store to back up and keep consistent, and no single transaction.

## Consequences

Positive:

- A new resource is audited by implementing `IAuditable`; "same transaction" is structural.
- A failed save (version conflict, constraint, connection loss) leaves neither the change nor its record;
  the delete retry discards the pending record with the change, so a won race has exactly one record.
- Records survive even an owner-level `UPDATE`, `DELETE` or `TRUNCATE`.

Negative / trade-offs:

- `ExecuteUpdate`, `ExecuteDelete` and raw SQL bypass the interceptor and write no record; such code
  needs review and an explicit record.
- Records are kept forever (FR-118). A retention job will need a role that may bypass the triggers,
  which the runtime role must not have (OPS-01, Phase 3).
- Another database provider must add its own equivalent of the triggers.

## Implementation

- [IAuditable.cs](../../backend/src/Acme.Ticketing.Domain/Common/IAuditable.cs), [AuditRecord.cs](../../backend/src/Acme.Ticketing.Domain/Audit/AuditRecord.cs), [AuditChange.cs](../../backend/src/Acme.Ticketing.Domain/Audit/AuditChange.cs)
- [AuditTrailInterceptor.cs](../../backend/src/Acme.Ticketing.Infrastructure/Persistence/Interceptors/AuditTrailInterceptor.cs), [Infrastructure DependencyInjection.cs](../../backend/src/Acme.Ticketing.Infrastructure/DependencyInjection.cs) (interceptor order)
- [AuditRecordConfiguration.cs](../../backend/src/Acme.Ticketing.Infrastructure/Persistence/Configurations/AuditRecordConfiguration.cs), [AddOrganizersAndAuditTrail migration](../../backend/src/Acme.Ticketing.Infrastructure/Persistence/Migrations/20261130182955_AddOrganizersAndAuditTrail.cs)
- [AuditRecordReader.cs](../../backend/src/Acme.Ticketing.Infrastructure/Persistence/Repositories/AuditRecordReader.cs), [AuditRecordService.cs](../../backend/src/Acme.Ticketing.Application/Audit/AuditRecordService.cs), [AuditRecordsController.cs](../../backend/src/Acme.Ticketing.Api/Controllers/V1/AuditRecordsController.cs)
- [CorrelationContext.cs](../../backend/src/Acme.Ticketing.Api/Middleware/CorrelationContext.cs)
- [AuditTrailTests.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/Audit/AuditTrailTests.cs), [AuditAppendOnlyTests.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/Audit/AuditAppendOnlyTests.cs), [ListAuditRecordsTests.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/Audit/ListAuditRecordsTests.cs), [AuditRecordsOpenApiTests.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/OpenApi/AuditRecordsOpenApiTests.cs)
