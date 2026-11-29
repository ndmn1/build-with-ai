# Data Model: Foundation + Events CRUD

**Feature**: 001-foundation-events-crud | **Date**: 2026-11-29

Naming: C# members are PascalCase. Tables and columns are snake_case, with plural table names
(`EFCore.NamingConventions`). All timestamps are UTC `DateTimeOffset` truncated to microseconds
(research R5).

## Base types (Domain)

| Type | Members | Notes |
|---|---|---|
| `Entity` (abstract) | `Guid Id` (UUID v7, set at construction), `long Version`, `DateTimeOffset CreatedAt`, `string CreatedBy`, `DateTimeOffset UpdatedAt`, `string UpdatedBy` | Audit and version fields are set by the persistence interceptor, never by callers or request bodies (`D04`, `D06`, `D07`, `DAT-04`). |
| `ITenantOwned` | `Guid TenantId` | Stamped on insert from `ITenantContext`. Never changes after insert. Scoped by the `Tenant` named query filter (constitution II). |
| `ISoftDeletable` | `bool IsDeleted`, `DateTimeOffset? DeletedAt`, `string? DeletedBy` | A delete becomes an update that sets these fields. Hidden by the `SoftDelete` named query filter (`D05`). |

The Domain project references no EF Core, ASP.NET Core or database package. These are plain C#
types (`TST-05`).

## Event

`Event : Entity, ITenantOwned, ISoftDeletable`. Table `events`.

| Field | C# type | Column | DB type (PostgreSQL) | Null | Rules |
|---|---|---|---|---|---|
| Id | `Guid` | `id` | `uuid` | no | PK. UUID v7. |
| TenantId | `Guid` | `tenant_id` | `uuid` | no | Owning organizer. From `ITenantContext`, never from the request (FR-022). |
| Title | `string` | `title` | `varchar(200)` | no | Trimmed; 1–200 chars after trimming (FR-020). |
| Description | `string?` | `description` | `varchar(4000)` | yes | ≤ 4 000 chars. Empty string is stored as `null`. |
| StartsAt | `DateTimeOffset` | `starts_at` | `timestamptz` | no | UTC. On create, must not be before "now". |
| EndsAt | `DateTimeOffset` | `ends_at` | `timestamptz` | no | UTC. Strictly after `StartsAt`. |
| Version | `long` | `version` | `bigint` | no | Concurrency token. 1 on insert, +1 on every update or delete. |
| CreatedAt | `DateTimeOffset` | `created_at` | `timestamptz` | no | Set on insert. |
| CreatedBy | `string` | `created_by` | `varchar(100)` | no | From `ICurrentUser` (`"system"` in 001). |
| UpdatedAt | `DateTimeOffset` | `updated_at` | `timestamptz` | no | Set on insert (= CreatedAt) and on every update (FR-021: "on every save"). |
| UpdatedBy | `string` | `updated_by` | `varchar(100)` | no | As above. |
| IsDeleted | `bool` | `is_deleted` | `boolean` | no | Default `false`. |
| DeletedAt | `DateTimeOffset?` | `deleted_at` | `timestamptz` | yes | Set by delete. |
| DeletedBy | `string?` | `deleted_by` | `varchar(100)` | yes | Set by delete. |

### Constraints and indexes (`DAT-05`)

| Name | Definition | Purpose |
|---|---|---|
| `pk_events` | PK (`id`) | Identity. |
| `ck_events_ends_after_starts` | `ends_at > starts_at` | Backs the domain rule at the database level. A violation maps to 409 (FR-030). |
| `ix_events_tenant_id_starts_at_id` | (`tenant_id`, `starts_at`, `id`) | Default list order and start-range filter. |
| `ix_events_tenant_id_created_at_id` | (`tenant_id`, `created_at`, `id`) | Sort by created time. |

There is **no unique constraint on title** (clarification Q4): an organizer may have several
events with the same title and start time.

### Domain behaviour

| Operation | Signature (conceptual) | Rules enforced (throw `DomainValidationException(field, message)`) |
|---|---|---|
| Create | `Event.Create(title, description, startsAt, endsAt, now)` | Title trimmed, non-empty, ≤ 200. Description ≤ 4 000. Both times normalised to UTC. `endsAt > startsAt`. `startsAt >= now`. |
| Update | `event.Update(title, description, startsAt, endsAt, now)` | Same title, description and end rules. `startsAt` may equal the **current** stored `StartsAt` even if that is now in the past. Otherwise `startsAt >= now` (spec edge case). |
| Delete | handled by persistence (`ISoftDeletable`) | Already-deleted events are invisible (filtered), so deleting again → not found. |

The `TenantId`, audit fields, `Version` and deletion fields have no public setters on the domain
API. Only the persistence interceptor writes them.

### State transitions

```text
            Create                 Update (version must match)
 (none) ──────────────► Active ◄─────────────────────────────┐
                          │ └─────────────────────────────────┘
                          │ Delete (no version)
                          ▼
                       Deleted   (terminal in 001: no undelete; invisible to every
                                  read, list, count, update and delete)
```

## Organizer (reference only)

There is no table in 001. An organizer is referenced only by `TenantId`. The single default
organizer is `Tenancy:DefaultTenantId` (required, non-empty GUID, validated at startup). In 002 this
GUID becomes the first tenant row, so existing events need no data change (FR-040).

## Actor (reference only)

A string identifier written into `CreatedBy` / `UpdatedBy` / `DeletedBy`. It's `"system"` in 001
(`SystemCurrentUser`) and the signed-in user ID from 002.

## Application-level models

| Model | Fields | Used by |
|---|---|---|
| `CreateEventCommand` | Title, Description?, StartsAt, EndsAt | `IEventService.CreateAsync` |
| `UpdateEventCommand` | Id, Title, Description?, StartsAt, EndsAt, Version | `IEventService.UpdateAsync` |
| `ListEventsQuery` | Page, PageSize, Title?, StartsFrom?, StartsTo?, SortField, SortDescending | `IEventService.ListAsync` |
| `EventResponse` | Id, Title, Description?, StartsAt, EndsAt, Version, CreatedAt, CreatedBy, UpdatedAt, UpdatedBy | All event reads and writes. No `TenantId` and no deletion fields (FR-029, `API-08`). |
| `PagedResult<T>` | Items, Page, PageSize, TotalCount, TotalPages | List results. The envelope filter maps paging to `meta`. |

## Repository and unit of work (Application abstractions, `DAT-01`)

| Interface | Members |
|---|---|
| `IRepository<T> where T : Entity` | `GetByIdAsync(id, ct)`, `ListAsync(PageRequest, ct)`, `ExistsAsync(id, ct)`, `Add(entity)`, `Update(entity)`, `Remove(entity)`, `SetOriginalVersion(entity, version)` |
| `IEventRepository : IRepository<Event>` | `SearchAsync(ListEventsQuery, ct)` (filtering and allow-listed sorting) |
| `IUnitOfWork` | `SaveChangesAsync(ct)` |

Every member that does I/O takes a `CancellationToken` (`OBS-06`).

## Development seed data (`DAT-06`, FR-017)

`DevDataSeeder` inserts a fixed set of about 10 events with **deterministic IDs** for the default
tenant, only where the ID doesn't already exist. It runs only when the environment is
`Development` or `Testing`, so running it twice changes nothing.
