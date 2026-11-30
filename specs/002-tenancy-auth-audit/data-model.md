# Data Model: Multi-Tenancy, Authentication, Authorization and Audit Trail

**Feature**: 002-tenancy-auth-audit | **Date**: 2026-12-01

This extends [001 data-model.md](../001-foundation-events-crud/data-model.md). Its naming rules
apply: PascalCase in C#, snake_case plural tables, UTC `DateTimeOffset` truncated to microseconds.
Base types (`Entity`, `ITenantOwned`, `ISoftDeletable`) are unchanged, and `Event` keeps every
field and rule. What changes for `Event` is listed at the end.

## Organizer (new)

`Organizer : Entity`. Table `organizers`. **Not** `ITenantOwned`: it is the tenant, so no tenant
filter applies to it. It is read only by the organizer check (`IOrganizerDirectory`) and written
only by migrations, setup scripts and the development seeder (FR-128).

| Field | C# type | Column | DB type | Null | Rules |
|---|---|---|---|---|---|
| Id | `Guid` | `id` | `uuid` | no | PK. Equals the `tenant_id` claim value. Set by the script that adds the organizer, not generated, so any GUID version is accepted (justified `D04` deviation, plan.md Complexity Tracking). |
| Name | `string` | `name` | `varchar(200)` | no | Trimmed, 1–200 chars. |
| Status | `OrganizerStatus` | `status` | `varchar(20)` | no | `Active` or `Suspended`, stored as text. |
| Version, CreatedAt/By, UpdatedAt/By | from `Entity` | | | no | As in 001. Scripts set `created_by` / `updated_by` to `migration` or the operator's name. |

Constraints: `pk_organizers`; `ck_organizers_status` (`status IN ('Active','Suspended')`).

Domain behaviour:

| Operation | Rules |
|---|---|
| `Organizer.Create(id, name)` | `id` non-empty; name rules above. Status `Active`. Uses a new protected `Entity(Guid id)` constructor, because the ID comes from the identity provider rather than `Guid.CreateVersion7()`. |
| `Suspend()` / `Reactivate()` | Set status. Idempotent. No other data changes (FR-128). |

State transitions: `Active ⇄ Suspended`. There is no deleted state; foreign keys from `events` and
`audit_records` (`ON DELETE RESTRICT`) prevent removing an organizer that owns data.

Rows created by migration `AddOrganizersAndAuditTrail` (research R28):

| Id | Name | Status |
|---|---|---|
| `0193f1d2-0000-7000-8000-000000000001` | Default organizer | Active |
| each other distinct `events.tenant_id` | `Organizer <id>` | Active |

Development and Testing seed data adds (fixed IDs, idempotent, `DAT-06`):

| Id | Name | Status |
|---|---|---|
| `0193f1d2-0000-7000-8000-000000000002` | Second demo organizer | Active |
| `0193f1d2-0000-7000-8000-000000000003` | Suspended demo organizer | Suspended |

## AuditRecord (new)

`AuditRecord : Entity, ITenantOwned`. Table `audit_records`. Append-only: private setters, created
only through `AuditRecord.Create(...)`, never updated or deleted (FR-116). Not `ISoftDeletable`
and not `IAuditable`.

| Field | C# type | Column | DB type | Null | Rules |
|---|---|---|---|---|---|
| Id | `Guid` | `id` | `uuid` | no | PK, UUID v7. |
| TenantId | `Guid` | `tenant_id` | `uuid` | no | Stamped from `ITenantContext` like every tenant-owned insert. FK → `organizers.id`. |
| OccurredAt | `DateTimeOffset` | `occurred_at` | `timestamptz` | no | Time of the change (`TimeProvider`). |
| ActorId | `string` | `actor_id` | `varchar(100)` | no | User identifier claim, or `system` for non-request work. |
| ActorName | `string?` | `actor_name` | `varchar(200)` | yes | Display name claim at the time of the action. `null` if the credential had none. Never an email address. |
| Action | `string` | `action` | `varchar(100)` | no | `<itemType>.<verb>`, e.g. `event.created`, `event.updated`, `event.deleted`. |
| ItemType | `string` | `item_type` | `varchar(50)` | no | `event` in this feature. |
| ItemId | `Guid` | `item_id` | `uuid` | no | ID of the changed item. No FK (the item may be soft-deleted, and later types live in other tables). |
| Outcome | `AuditOutcome` | `outcome` | `varchar(20)` | no | `Succeeded` only in this feature (FR-115); stored as text so later outcomes need no schema change. |
| CorrelationId | `string` | `correlation_id` | `varchar(128)` | no | Request `X-Correlation-ID`, or a generated ID for non-request work. |
| Changes | `IReadOnlyList<AuditChange>` | `changes` | `jsonb` | no | `[]` for create/delete and for an update that changed nothing. |
| Version, CreatedAt/By, UpdatedAt/By | from `Entity` | | | no | Filled on insert by the 001 interceptor (constitution IV); never change afterwards. |

`AuditChange` (value object, serialised into `changes`): `Field` (camelCase API field name),
`OldValue` (`string?`), `NewValue` (`string?`). Values use the API's text form: timestamps
`yyyy-MM-ddTHH:mm:ss.ffffffZ`, numbers invariant culture, `null` as JSON null.

Domain behaviour:

| Operation | Rules (throw `DomainValidationException`) |
|---|---|
| `AuditRecord.Create(actorId, actorName, action, itemType, itemId, occurredAt, correlationId, changes)` | `actorId` 1–100 chars; `actorName` cut to 200 chars, blank → `null`; `action` 1–100; `itemType` 1–50; `itemId` non-empty; `correlationId` 1–128; `changes` non-null. Outcome `Succeeded`. `occurredAt` → UTC microseconds. |

Constraints and indexes:

| Name | Definition | Purpose |
|---|---|---|
| `pk_audit_records` | PK (`id`) | Identity. |
| `fk_audit_records_organizers_tenant_id` | `tenant_id` → `organizers.id`, `ON DELETE RESTRICT` | Every record belongs to a known organizer. |
| `ix_audit_records_tenant_id_occurred_at_id` | (`tenant_id`, `occurred_at` desc, `id` desc) | Default list order, time range, action filter. |
| `ix_audit_records_tenant_id_item_type_item_id_occurred_at` | (`tenant_id`, `item_type`, `item_id`, `occurred_at` desc) | History of one item. |
| `ix_audit_records_tenant_id_actor_id_occurred_at` | (`tenant_id`, `actor_id`, `occurred_at` desc) | What one user did. |
| trigger `trg_audit_records_no_update_delete` | `BEFORE UPDATE OR DELETE FOR EACH ROW` → raise | Append-only (research R30). |
| trigger `trg_audit_records_no_truncate` | `BEFORE TRUNCATE FOR EACH STATEMENT` → raise | Append-only. |

Retention: kept indefinitely; nothing removes records in this feature (FR-118). A future retention
job would need a role that may bypass the triggers, which the service's runtime role does not
have.

## Changes to Event

| Change | Detail |
|---|---|
| Implements `IAuditable` | `AuditItemType => "event"` (explicit implementation, not mapped, not in the API). |
| New FK | `fk_events_organizers_tenant_id`: `tenant_id` → `organizers.id`, `ON DELETE RESTRICT`. |
| Actor fields | `CreatedBy`, `UpdatedBy`, `DeletedBy` hold the user identifier claim (`sub`) instead of `system` (FR-104). Existing rows keep `system`. |
| Unchanged | Fields, rules, indexes, response shape (FR-126). |

## Identity model (not stored)

| Concept | Where it lives | Notes |
|---|---|---|
| User | Credential claims | `sub` (actor ID), `name` (display name), `tenant_id`, `role` (claim names are settings, research R25). |
| Role | Application `Identity/Roles` | `organizer-admin`, `event-manager`, `door-staff`. |
| Permission | Application `Identity/Permissions` | `events:read`, `events:write`, `audit:read`. |
| Role → permissions | Application `Identity/RolePermissions` | The only copy of the FR-110 table. |

| Role | `events:read` | `events:write` | `audit:read` |
|---|---|---|---|
| `organizer-admin` | ✓ | ✓ | ✓ |
| `event-manager` | ✓ | ✓ | |
| `door-staff` | ✓ | | |

Several roles → union of their permissions. Unknown roles → ignored. No recognised role → no
permissions → 403 on every organizer operation.

## Application abstractions (new and changed)

| Type | Kind | Members / purpose |
|---|---|---|
| `ITenantContext` | changed | `Guid TenantId` (throws `TenantNotResolvedException` when unset), `bool HasTenant`. |
| `TenantContext` | new, scoped | Implements `ITenantContext`; `Use(Guid)` once per scope. |
| `ICurrentUser` | changed | `string UserId`, `string? DisplayName`. |
| `CurrentUser` | new, scoped | Implements `ICurrentUser`; `Use(userId, displayName)` once per scope (a second call throws); `system` and `null` display name until set. |
| `IOrganizerDirectory` | new | `Task<bool> IsActiveAsync(Guid organizerId, CancellationToken)`. |
| `IAuditRecordReader` | new | `Task<(IReadOnlyList<AuditRecord> Items, int TotalCount)> SearchAsync(ListAuditRecordsQuery, CancellationToken)`. No write members. |
| `IAuditRecordService` / `AuditRecordService` | new | `ListAsync(ListAuditRecordsQuery, ct) → PagedResult<AuditRecordResponse>`. |
| `ListAuditRecordsQuery` | new | `Page`, `PageSize`, `ItemType?`, `ItemId?`, `ActorId?`, `Action?`, `OccurredFrom?`, `OccurredTo?`. |
| `AuditRecordResponse` | new | `Id`, `OccurredAt`, `Actor { Id, Name? }`, `Action`, `ItemType`, `ItemId`, `Outcome`, `CorrelationId`, `Changes[] { Field, OldValue?, NewValue? }`. No `TenantId` (`API-08`). |

## Request validation (`API-04`)

`ListAuditRecordsRequest` (Api, FluentValidation):

| Field | Rule |
|---|---|
| `page` | ≥ 1, default 1 |
| `pageSize` | 1–100, default 20 |
| `itemType` | ≤ 50 chars |
| `itemId` | GUID (binding) |
| `actorId` | ≤ 100 chars |
| `action` | ≤ 100 chars |
| `occurredFrom`, `occurredTo` | ISO 8601 with offset (strict binder); `occurredFrom < occurredTo` when both set |
| anything else | 400 (`AllowedQueryParameters`) |
