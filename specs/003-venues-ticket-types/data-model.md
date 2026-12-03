# Data Model: Venues and Ticket Types

**Feature**: 003-venues-ticket-types | **Date**: 2026-12-02

This extends [001 data-model.md](../001-foundation-events-crud/data-model.md) and
[002 data-model.md](../002-tenancy-auth-audit/data-model.md). Their naming rules still apply:
PascalCase in C#, snake_case plural tables, and UTC `DateTimeOffset` truncated to microseconds.
The base types (`Entity`, `ITenantOwned`, `ISoftDeletable`, `IAuditable`), `Organizer` and
`AuditRecord` do not change. The changes to `Event` are listed below.

```text
Organizer 1 ──< Venue 1 ──0..< Event 1 ──< TicketType     (Event.VenueId is optional)
Organizer 1 ──< Event
Organizer 1 ──< TicketType  (TenantId; always equals its event's TenantId)
```

## Venue (new)

`Venue : Entity, ITenantOwned, IAuditable` (`AuditItemType` = `venue`). Table `venues`. Hard
delete (`D05`). Tenant filter applies; no soft-delete filter.

| Field | C# type | Column | DB type | Null | Rules |
|---|---|---|---|---|---|
| Id | `Guid` | `id` | `uuid` | no | PK, UUID v7. |
| TenantId | `Guid` | `tenant_id` | `uuid` | no | Stamped on insert, immutable. FK → `organizers.id` `RESTRICT`. |
| Name | `string` | `name` | `varchar(200)` | no | Trimmed, 1–200 chars. Unique per organizer, ignoring case. |
| *(shadow)* NormalizedName | `string` | `normalized_name` | `varchar(200)` | no | `GENERATED ALWAYS AS (lower(name)) STORED`. Not in Domain, not audited. |
| AddressLine1 | `string` | `address_line1` | `varchar(200)` | no | Trimmed, 1–200. |
| AddressLine2 | `string?` | `address_line2` | `varchar(200)` | yes | Trimmed, ≤ 200; blank → `null`. |
| City | `string` | `city` | `varchar(100)` | no | Trimmed, 1–100. |
| Region | `string?` | `region` | `varchar(100)` | yes | Trimmed, ≤ 100; blank → `null`. |
| PostalCode | `string?` | `postal_code` | `varchar(20)` | yes | Trimmed, ≤ 20; blank → `null`. |
| Country | `string` | `country` | `char(2)` | no | ISO 3166-1 alpha-2, stored upper-case (`CountryCodes`, research R42). |
| TimeZone | `string` | `time_zone` | `varchar(64)` | no | IANA ID in the canonical spelling from `ITimeZoneCatalog` (research R42). |
| Capacity | `int` | `capacity` | `integer` | no | 1–1 000 000. |
| Version, CreatedAt/By, UpdatedAt/By | from `Entity` | | | no | As in 001 and 002. |

Domain behaviour (throws `DomainValidationException` with the camelCase field name):

| Operation | Rules |
|---|---|
| `Venue.Create(name, addressLine1, addressLine2, city, region, postalCode, country, timeZone, capacity)` | Field rules above. `timeZone` must already be canonical: the service resolves it first, and Domain checks 1–64 chars. `country` must be in `CountryCodes`. |
| `venue.Update(…same fields…, eventsOverNewCapacity)` | Field rules. If `capacity` decreases and `eventsOverNewCapacity > 0` → `capacity`: "{n} event(s) at this venue offer more tickets than the new capacity." (FR-206). |

Constraints and indexes:

| Name | Definition | Purpose |
|---|---|---|
| `pk_venues` | PK (`id`) | Identity. |
| `fk_venues_organizers_tenant_id` | `tenant_id` → `organizers.id`, `RESTRICT` | Known organizer. |
| `ck_venues_capacity_range` | `capacity BETWEEN 1 AND 1000000` | `DAT-05`. |
| `ux_venues_tenant_id_normalized_name` | UNIQUE (`tenant_id`, `normalized_name`) | FR-203, also under races (research R41). |
| `ix_venues_tenant_id_city_id` | (`tenant_id`, `city`, `id`) | Sort and filter by city. |
| `ix_venues_tenant_id_created_at_id` | (`tenant_id`, `created_at`, `id`) | Sort by created time. |

The default sort is `ORDER BY name, id` in the database. PostgreSQL finds the organizer's rows
through the unique index prefix (`tenant_id`) and sorts them before paging. With 1 000 venues per
organizer (SC-206) a separate name index is not needed. The performance test confirms this.

## TicketType (new)

`TicketType : Entity, ITenantOwned, IAuditable` (`AuditItemType` = `ticket-type`). Table
`ticket_types`. Hard delete (`D05`). Created, changed and removed only through its `Event`
(research R39). Tenant filter applies.

| Field | C# type | Column | DB type | Null | Rules |
|---|---|---|---|---|---|
| Id | `Guid` | `id` | `uuid` | no | PK, UUID v7. |
| TenantId | `Guid` | `tenant_id` | `uuid` | no | Stamped on insert. Equals the event's organizer, because the event was loaded through the tenant filter in the same request. FK → `organizers.id` `RESTRICT`. |
| EventId | `Guid` | `event_id` | `uuid` | no | FK → `events.id` `NO ACTION` (EF Core `ClientCascade`, see constraints). Never changes. |
| Name | `string` | `name` | `varchar(100)` | no | Trimmed, 1–100. Unique per event, ignoring case. |
| *(shadow)* NormalizedName | `string` | `normalized_name` | `varchar(100)` | no | `GENERATED ALWAYS AS (lower(name)) STORED`. |
| Description | `string?` | `description` | `varchar(1000)` | yes | ≤ 1 000; blank → `null`. |
| Price | `decimal` | `price` | `numeric` (no fixed scale) | no | 0–1 000 000; no more decimals than the currency allows; scale normalized to the currency's minor units (research R43). |
| Currency | `string` | `currency` | `char(3)` | no | ISO 4217 code with minor units (`CurrencyCodes`), stored upper-case. |
| Quantity | `int` | `quantity` | `integer` | no | 1–1 000 000. |
| SalesStartsAt | `DateTimeOffset?` | `sales_starts_at` | `timestamptz` | yes | UTC microseconds. |
| SalesEndsAt | `DateTimeOffset?` | `sales_ends_at` | `timestamptz` | yes | UTC microseconds. |
| Version, CreatedAt/By, UpdatedAt/By | from `Entity` | | | no | As in 001. Ticket type changes never touch the event's version or stamps (FR-213). |

`TicketType` field rules (in `TicketType`, called by the aggregate):

| Rule | Field key | Message |
|---|---|---|
| name 1–100 after trimming | `name` | "Name is required." / "Name must be at most 100 characters." |
| description ≤ 1 000 | `description` | "Description must be at most 1000 characters." |
| currency known | `currency` | "Currency must be an ISO 4217 code, for example EUR." |
| 0 ≤ price ≤ 1 000 000 | `price` | "Price must be between 0 and 1000000." |
| price decimals ≤ currency minor units | `price` | "EUR prices can have at most 2 decimal places." |
| 1 ≤ quantity ≤ 1 000 000 | `quantity` | "Quantity must be between 1 and 1000000." |
| sales end > sales start (both set) | `salesEndsAt` | "Sales end must be after sales start." |

Constraints and indexes:

| Name | Definition | Purpose |
|---|---|---|
| `pk_ticket_types` | PK (`id`) | Identity. |
| `fk_ticket_types_events_event_id` | `event_id` → `events.id`, `NO ACTION` (EF Core `DeleteBehavior.ClientCascade`) | Owned by an event. EF Core deletes a ticket type removed from `Event.TicketTypes`; the database still refuses deleting an event row that has ticket types. Events are only soft-deleted, so the ticket types stay with the deleted event. |
| `fk_ticket_types_organizers_tenant_id` | `tenant_id` → `organizers.id`, `RESTRICT` | Known organizer. |
| `ck_ticket_types_price_range` | `price >= 0 AND price <= 1000000 AND scale(price) <= 4` | `DAT-05` (research R43). |
| `ck_ticket_types_currency_format` | `currency ~ '^[A-Z]{3}$'` | `DAT-05`. |
| `ck_ticket_types_quantity_range` | `quantity BETWEEN 1 AND 1000000` | `DAT-05`. |
| `ck_ticket_types_sales_period` | `sales_starts_at IS NULL OR sales_ends_at IS NULL OR sales_ends_at > sales_starts_at` | `DAT-05`. |
| `ux_ticket_types_event_id_normalized_name` | UNIQUE (`event_id`, `normalized_name`) | FR-214, also under races. |
| `ix_ticket_types_event_id_price_id` | (`event_id`, `price`, `id`) | Default list order. |
| `ix_ticket_types_tenant_id` | (`tenant_id`) | EF Core convention index for `fk_ticket_types_organizers_tenant_id`: no other index leads with `tenant_id`. |

The event-level rules (sum ≤ capacity, one currency, at most 50, sales end ≤ event end) span
several rows or tables, so they are enforced by the aggregate under the R40 locks, not by
constraints.

## Changes to Event

| Change | Detail |
|---|---|
| `VenueId` (`Guid?`) | Column `venue_id uuid NULL`. FK `fk_events_venues_venue_id` → `venues.id` `ON DELETE SET NULL` (only soft-deleted events can still point at a venue being deleted; research R44). Index `ix_events_tenant_id_venue_id` (`tenant_id`, `venue_id`), plus the EF Core convention index `ix_events_venue_id` (`venue_id`) for the foreign key, used by the `ON DELETE SET NULL` lookup when a venue is deleted. Audited automatically as `venueId` (FR-223). |
| `Venue` (`Venue?`) | Read-only navigation, loaded for responses (`Include`). Not mapped to the response directly; the mapper projects `{ Id, Name }`. |
| `TicketTypes` (`IReadOnlyCollection<TicketType>`) | Backing-field collection, loaded only for changes (research R39). Never in a response. |
| `TicketsOffered` (`long`, computed, not mapped) | Sum of `TicketTypes.Quantity` (valid only when loaded). |
| `Create(title, description, startsAt, endsAt, venue, now)` | 001 rules unchanged. The new event has no ticket types, so any venue fits. |
| `Update(title, description, startsAt, endsAt, venue, now)` | 001 rules, plus: if `venue` is set and `TicketsOffered > venue.Capacity` → `venueId` "The event offers {n} tickets but the venue holds {capacity}." (FR-210); if a ticket type's `SalesEndsAt` > the new `endsAt` → `endsAt` "End can't be before the sales end of ticket type '{name}'." (FR-217); if a ticket type has no `SalesEndsAt` and its `SalesStartsAt` ≥ the new `endsAt` → `endsAt` "End must be after the sales start of ticket type '{name}'." (FR-217). Sets `VenueId`. |
| `AddTicketType(name, description, price, currency, quantity, salesStartsAt, salesEndsAt, now) → TicketType` | See "Aggregate rules". |
| `UpdateTicketType(ticketTypeId, …same fields…, now) → TicketType` | Same rules, with the updated ticket type's current quantity and name excluded from the sum and the name check. Unknown ID → `null`, which the service turns into 404. |
| `RemoveTicketType(ticketTypeId, now) → bool` | Ended-event rule only. Removes it from the collection, and EF Core deletes the orphan (`ClientCascade`; with `Restrict` EF Core would throw instead). |
| Unchanged | 001/002 fields, rules, soft delete, indexes. `EventResponse` gains only `venue` (FR-209). |

### Aggregate rules (checked in this order; first failure wins)

| # | Rule | Field key | Message |
|---|---|---|---|
| 1 | Event not ended (`EndsAt > now`) (FR-219) | `eventId` | "The event has ended; its ticket types can't be changed." |
| 2 | Ticket type field rules (table above) | per field | per field |
| 3 | At most 50 ticket types (create only) (FR-213) | `eventId` | "An event can have at most 50 ticket types." |
| 4 | Same currency as the other ticket types (FR-215) | `currency` | "All ticket types of this event use {currency}." |
| 5 | `salesEndsAt ≤ EndsAt`; if only `salesStartsAt` is set, `salesStartsAt < EndsAt` (FR-217) | `salesEndsAt` / `salesStartsAt` | "Sales end can't be after the event ends." / "Sales start must be before the event ends." |
| 6 | Name not used by another ticket type of this event, ignoring case (FR-214) | — | Conflict (409): "This event already has a ticket type with this name." Thrown as `DomainConflictException`, mapped to 409. |
| 7 | If `Venue` is set: other ticket types' quantities + this quantity ≤ `Venue.Capacity` (FR-216) | `quantity` | "The venue holds {capacity} tickets and this event already offers {offered}; this change would offer {total}." |

`DomainConflictException` (new, Domain `Common`) is a domain rule whose answer is 409, not 400. The
global exception handler maps it to 409, just like `ConflictException`.

## Application abstractions (new and changed)

| Type | Kind | Members / purpose |
|---|---|---|
| `IUnitOfWork` | changed | + `Task ExecuteInTransactionAsync(Func<CancellationToken, Task> work, CancellationToken)` and `Task<T> ExecuteInTransactionAsync<T>(Func<CancellationToken, Task<T>>, CancellationToken)` (research R40). |
| `IEventRepository` | changed | + `Task<EventLock?> LockAsync(Guid eventId, ct)` (`FOR UPDATE`; `null` = not found; `EventLock(Guid? VenueId)` carries the locked row's `venue_id`); `Task<Event?> GetForChangeAsync(Guid id, ct)` (tracked, with `Venue` and `TicketTypes`; called only after every lock is held, so the loaded capacity is current); `Task<int> CountAtVenueAsync(Guid venueId, ct)`; `Task<int> CountOverCapacityAsync(Guid venueId, int capacity, ct)`; `SearchAsync` honours `VenueId`; `Update` marks only the root entry. |
| `IVenueRepository` | new | `IRepository<Venue>` + `LockAsync(Guid id, bool exclusive, ct)`, `NameExistsAsync(string name, Guid? exceptId, ct)`, `SearchAsync(ListVenuesQuery, ct)`. |
| `ITicketTypeRepository` | new | `GetAsync(Guid eventId, Guid id, ct)` (untracked), `SearchAsync(ListTicketTypesQuery, ct) → (Items, TotalCount, TicketsOffered)`, `MarkUpdated(TicketType)` (sets only that entry to `Modified`, so an update that changes nothing still gets a new version and an `updated` audit record with an empty change list). Writes go through the event aggregate. |
| `ITimeZoneCatalog` | new | `bool TryGetCanonicalId(string? input, out string canonicalId)`. Infrastructure: NodaTime TZDB. |
| `IVenueService` / `VenueService` | new | `CreateAsync`, `GetAsync`, `ListAsync`, `UpdateAsync`, `DeleteAsync`. |
| `ITicketTypeService` / `TicketTypeService` | new | `CreateAsync(eventId, …)`, `GetAsync(eventId, id)`, `ListAsync`, `UpdateAsync`, `DeleteAsync(eventId, id)`. |
| `IEventService` / `EventService` | changed | Create and update resolve and lock the venue. Update runs in a transaction with the event lock. |
| `PagedResult<T>` | changed | + optional `IReadOnlyDictionary<string, object>? Extra` (research R47). |
| `Permissions` | changed | + `VenuesRead` `venues:read`, `VenuesWrite` `venues:write`, `TicketTypesRead` `ticket-types:read`, `TicketTypesWrite` `ticket-types:write`. |
| `RolePermissions` | changed | FR-220 columns (below). |

Commands, queries and responses (records):

| Type | Fields |
|---|---|
| `CreateVenueCommand` | `Name, AddressLine1, AddressLine2?, City, Region?, PostalCode?, Country, TimeZone, Capacity` |
| `UpdateVenueCommand` | `Id` + the create fields + `Version` |
| `ListVenuesQuery` | `Page, PageSize, Name?, City?, Country?, SortField (Name/City/CreatedAt), SortDescending` |
| `VenueResponse` | `Id, Name, AddressLine1, AddressLine2?, City, Region?, PostalCode?, Country, TimeZone, Capacity, Version, CreatedAt, CreatedBy, UpdatedAt, UpdatedBy`. No `TenantId`. |
| `CreateTicketTypeCommand` | `EventId, Name, Description?, Price, Currency, Quantity, SalesStartsAt?, SalesEndsAt?` |
| `UpdateTicketTypeCommand` | `EventId, Id` + the create fields + `Version` |
| `ListTicketTypesQuery` | `EventId, Page, PageSize, SortField (Price/Name/SalesStartsAt/CreatedAt), SortDescending` |
| `TicketTypeResponse` | `Id, EventId, Name, Description?, Price, Currency, Quantity, SalesStartsAt?, SalesEndsAt?, Version, CreatedAt, CreatedBy, UpdatedAt, UpdatedBy`. No `TenantId`. |
| `CreateEventCommand` / `UpdateEventCommand` | + `VenueId?` |
| `ListEventsQuery` | + `VenueId?` |
| `EventResponse` | + `Venue: EventVenueResponse?` (`Id, Name`) |

## Identity model (changes)

| Role | `events:read` | `events:write` | `audit:read` | `venues:read` | `venues:write` | `ticket-types:read` | `ticket-types:write` |
|---|---|---|---|---|---|---|---|
| `organizer-admin` | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ |
| `event-manager` | ✓ | ✓ | | ✓ | ✓ | ✓ | ✓ |
| `door-staff` | ✓ | | | ✓ | | ✓ | |

## Audit records (changes)

New item types and actions: `venue` (`venue.created`, `venue.updated`, `venue.deleted`) and
`ticket-type` (`ticket-type.created`, `ticket-type.updated`, `ticket-type.deleted`). `event.updated`
may now contain a `venueId` change. There are no schema changes.

## Request validation (`API-04`)

Each request DTO has a FluentValidation validator in Api that repeats the field rules above
(Domain checks them again). Members are nullable, so a missing value is a field error. The
cross-row rules (aggregate rules 3–7, "venue not found", the capacity decrease, "in use") need
stored data, so they are checked in Application or Domain and come back in the same 400/409
format.

| Request | Fields and rules |
|---|---|
| `CreateVenueRequest` | `name` required ≤ 200 (trimmed); `addressLine1` required ≤ 200; `addressLine2` ≤ 200; `city` required ≤ 100; `region` ≤ 100; `postalCode` ≤ 20; `country` required, in `CountryCodes` (any case); `timeZone` required, known to `ITimeZoneCatalog`; `capacity` required, 1–1 000 000. |
| `UpdateVenueRequest` | Same + `version` required, > 0. |
| `ListVenuesRequest` | `page` ≥ 1; `pageSize` 1–100; `name` ≤ 200; `city` ≤ 100; `country` two letters; `sort` ∈ `name`, `city`, `createdAt` with optional `-`; others → 400. |
| `CreateTicketTypeRequest` | `name` required ≤ 100; `description` ≤ 1 000; `price` required, 0–1 000 000, decimals ≤ currency minor units (when the currency is known); `currency` required, in `CurrencyCodes`; `quantity` required, 1–1 000 000; `salesStartsAt` / `salesEndsAt` optional, with an offset; end > start when both are set. |
| `UpdateTicketTypeRequest` | Same + `version` required, > 0. |
| `ListTicketTypesRequest` | `page`, `pageSize` as above; `sort` ∈ `price`, `name`, `salesStartsAt`, `createdAt` with optional `-`; others → 400. |
| `CreateEventRequest` / `UpdateEventRequest` | + `venueId` optional GUID. |
| `ListEventsRequest` | + `venueId` optional GUID. |

## Seed data (Development and Testing, `DAT-06`)

Fixed IDs, and only missing rows are inserted (research R49):

| Venue | Organizer | City, country | Time zone | Capacity |
|---|---|---|---|---|
| Riverside Hall | Default | Berlin, DE | Europe/Berlin | 800 |
| Blue Note Club | Default | Amsterdam, NL | Europe/Amsterdam | 150 |
| City Park Grounds | Default | Berlin, DE | Europe/Berlin | 5 000 |
| Harbour Pavilion | Second demo | Hamburg, DE | Europe/Berlin | 400 |

Each of the ten sample events gets one of the default organizer's venues if it has none. Ticket
types are added only to sample events that have not ended (`EndsAt > now`); an ended sample event
gets its venue but no ticket types, because ended events are read-only (FR-219). A sample event
that has not ended gets two or three EUR ticket types (`General admission`, `VIP`, and for festivals `Weekend pass`),
whose total stays within that venue's capacity.

Seeding never fails because of rows someone added or changed; it leaves them as they are:

| Situation | What seeding does |
|---|---|
| The sample venue's organizer already has a venue with the sample's name, in any case (names are unique per organizer) | Skips that sample venue. Sample events meant for it get no venue, but still their ticket types. |
| A sample event already offers more tickets than its sample venue holds | Gives that event no venue (the capacity rule, FR-210). Its sample ticket types are still added, as there is no venue limit. |
| A sample ticket type no longer fits a changed sample event (another currency, a name already used ignoring case, the 50 limit, the venue's capacity) | Skips that ticket type: the aggregate's `DomainValidationException` or `DomainConflictException` is caught. The event's other sample ticket types are added. |
