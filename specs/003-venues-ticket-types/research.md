# Research: Venues and Ticket Types

**Feature**: 003-venues-ticket-types | **Date**: 2026-12-02

Every decision takes its stack from the configuration.md **Effective Answer** column, through the
constitution's Technology Stack table: `A02` modules Venues and TicketTypes, `D01`–`D07` (EF Core,
PostgreSQL by default, migrations, UUID v7, hard delete for everything except events and orders,
stamps, optimistic concurrency), `I02` permission policies, `I04` shared database + `TenantId`,
`SEC04` audit trail. Where configuration leaves a choice open, the decision and the alternatives
are recorded here. Numbering continues from features 001 (R1–R22) and 002 (R23–R37).

---

## R38. Resources, routes and permissions (`API-01`, `API-14`, `SEC-02`, FR-220)

- **Decision**:
  - Venues are a top-level resource: `/api/v1/venues` and `/api/v1/venues/{id}`. A venue belongs
    to the organizer and is shared by many events.
  - Ticket types are nested under their event: `/api/v1/events/{eventId}/ticket-types` and
    `/api/v1/events/{eventId}/ticket-types/{id}`. This is two levels, the maximum `API-14` allows,
    and it reflects real ownership (FR-213: a ticket type is reached only through its event).
  - Each resource gets its own `VenuesController` / `TicketTypesController`, `IVenueService` /
    `ITicketTypeService`, request DTOs with FluentValidation validators, and Mapperly mappers,
    the same way events do (research R2, R3, R16).
  - Four new permission constants in `Permissions`: `venues:read`, `venues:write`,
    `ticket-types:read`, `ticket-types:write`. `RolePermissions` gets the FR-220 columns:
    `organizer-admin` and `event-manager` get all four, and `door-staff` gets the two `:read`
    permissions. `AuthorizationSetup` already loops over `Permissions.All`, so each new constant
    becomes a policy with the active-organizer requirement, and nothing else changes.
  - Setting an event's venue stays under `events:write` (FR-208). The venue only has to be one of
    the caller's organizer's venues; reading it needs no `venues:read`.
- **Rationale**: Nesting ticket types gives "a ticket type of event A addressed through event B is
  not found" (US3-11) for free: the service loads the event first (tenant and soft-delete filters),
  then the ticket type by `(eventId, id)`. Reusing the `:read` / `:write` naming keeps the
  permission list in the shape 002 chose.
- **Alternatives considered**: Top-level `/api/v1/ticket-types?eventId=` (it makes the event an
  optional filter, while every ticket type operation needs it); one `catalog:write` permission for
  venues and ticket types (FR-220 lists them separately, and the storefront and door apps will
  want read-only access to one without the other).

## R39. Event aggregate owns its ticket types (`API-04`, FR-210, FR-213–FR-217, FR-219)

- **Decision**:
  - `TicketType` is its own entity (`Entity`, `ITenantOwned`, `IAuditable`), with its own ID,
    version and stamps (FR-224). It is changed only through the `Event` that owns it:
    `Event.AddTicketType(...)`, `Event.UpdateTicketType(...)` and `Event.RemoveTicketType(...)`.
    `Event` gets a read-only `TicketTypes` collection (a backing field EF Core maps).
  - These methods enforce every rule that involves several ticket types or the event: the event
    has not ended (FR-219), at most 50 ticket types (FR-213), one currency (FR-215), unique names
    ignoring case (FR-214), the sales end is not after the event end (FR-217), and tickets offered
    ≤ venue capacity (FR-216). The capacity comes from the event's `Venue` navigation, which the
    service loads under a lock (R40).
  - `TicketType` itself enforces its own field rules (name, description, price and currency,
    quantity, sales start before sales end).
  - `Event.Update(...)` gets the venue (or `null`) and checks FR-210 (tickets offered ≤ the new
    venue's capacity) and FR-217 (the new end is not before any sales end) against the loaded
    `TicketTypes`.
  - **Change tracking**: adding, changing or removing a ticket type leaves the `Event` entry
    `Unchanged`, so the version interceptor does not touch the event's version or update stamp
    (FR-213, clarification Q2), and the audit interceptor writes only a `ticket-type.*` record.
    `EventRepository.Update` marks only the root entry `Modified`. EF Core's `DbSet.Update` walks
    the graph and would mark every loaded ticket type `Modified` too, which would bump their
    versions and write false `ticket-type.updated` records.
  - The event is loaded with its ticket types only for changes (at most 50 rows). Reads and lists
    of events never load them.
- **Rationale**: These rules span all of an event's ticket types. If they live in the aggregate
  root, the Domain enforces them, which `API-04` requires and unit tests can cover. The service
  only loads state and locks rows. The limit of 50 keeps loading the whole collection cheap.
- **Alternatives considered**: An Application `TicketTypeRules` service with the cross-type checks
  (this leaves the business rules outside the Domain); `TicketType` as an EF owned type of `Event`
  (owned types share the owner's concurrency and change tracking, so a ticket type change would
  modify the event and bump its version, which clarification Q2 rules out; they also cannot have
  their own audited lifecycle); keeping running totals such as tickets offered on the event row
  (an extra field that can drift, and updating it changes the event's version).

## R40. Capacity under concurrency (FR-216, SC-203, clarification Q3)

- **Decision**: Run each change that can affect capacity in one explicit database transaction,
  take row locks in a fixed order, then load the state, check it and save.
  - `IUnitOfWork` gains `ExecuteInTransactionAsync(Func<CancellationToken, Task> work, ct)`
    (and a generic overload that returns a value). It uses read committed isolation, the default.
    The locks are held until commit, and the audit rows written by the interceptor share the
    same transaction.
  - New lock methods on the repositories (Application interfaces, Infrastructure SQL):
    `IEventRepository.LockAsync(eventId)` runs `SELECT … FOR UPDATE` and
    `IVenueRepository.LockAsync(venueId, exclusive)` runs `FOR UPDATE` or `FOR SHARE`. The lock
    SQL names `tenant_id` explicitly and, for events, `is_deleted = false`. It returns whether the
    row exists (the event lock also returns the row's `venue_id`), and a missing row is "not found" (ticket types) or "venue not found" (event's
    venue). The SQL is in Infrastructure only (`DAT-02`).
  - Lock order (no cycles, so no deadlocks):

    | Operation | Locks, in order |
    |---|---|
    | Ticket type create / update / delete | event `FOR UPDATE` → its venue `FOR SHARE` (if any) |
    | Event update | event `FOR UPDATE` → new venue `FOR SHARE` (if any) |
    | Event create with a venue | venue `FOR SHARE` |
    | Venue update | venue `FOR UPDATE` (events are only read, not locked) |
    | Venue delete | venue `FOR UPDATE` (events are only read, not locked) |
    | Event delete (soft) | unchanged from 001 (versioned `UPDATE`) |

  - Within each operation, the tracked state is loaded only after all its locks are held. Loading
    the event with its venue first and taking the venue lock afterwards would keep a capacity value
    read before a concurrent capacity decrease committed.

  - The event lock serializes every ticket-type change for that event and its venue changes. So
    the 50 limit, the currency, name uniqueness, the sales-end rule and the sum are always checked
    against committed data. The shared venue lock lets changes on different events at the same
    venue run in parallel. It still blocks a capacity decrease, which needs the exclusive lock,
    and the reverse.
  - A request that waited on a lock re-reads the state after getting it, so it gets the same
    capacity validation error it would get without the race. It never gets 409 (clarification
    Q3).
  - Optimistic versions (`D07`) still apply on top of the locks: a stale `version` gets 409 as
    before.
- **Rationale**: The rule compares the sum over many rows (ticket types) with a value in another
  table (venue capacity). Optimistic concurrency on single rows cannot protect it, and a check
  constraint cannot express it. Row locks are the simplest way to keep 0 violations and the
  required error type. Waits are short (a few rows per transaction), and only writers to the
  same event or venue contend.
- **Alternatives considered**: `SERIALIZABLE` isolation with retry (provider-neutral, but under the
  SC-203 load serialization failures can run out of retries, and the loser needs extra handling
  to get the capacity error rather than 409); bumping the event's version on every ticket type
  change, so the optimistic token serializes them (ruled out by clarification Q2, and the loser
  would get 409); PostgreSQL advisory locks keyed by ID (they work, but they live outside the
  rows they protect and need a key scheme); a trigger that checks the sum (business logic in SQL,
  provider-specific, and the error is hard to map to the field message).

## R41. Case-insensitive unique names (FR-203, FR-214, FR-225, `DAT-05`)

- **Decision**:
  - Domain trims names. Uniqueness ignores letter case: `Main Hall` and ` main hall ` clash.
  - Each table gets a stored generated column, `normalized_name varchar(…) GENERATED ALWAYS AS
    (lower(name)) STORED`, mapped as an EF Core **shadow** property with
    `HasComputedColumnSql(..., stored: true)`. It has a unique index: venues
    `ux_venues_tenant_id_normalized_name` on (`tenant_id`, `normalized_name`); ticket types
    `ux_ticket_types_event_id_normalized_name` on (`event_id`, `normalized_name`).
  - The service checks first, so the common case gets a clear message: venues with
    `IVenueRepository.NameExistsAsync(name, exceptId)`, and ticket types in the aggregate, which
    has all names loaded and throws the new Domain `DomainConflictException`. The global
    exception handler maps it to 409, as it does `ConflictException`. Ticket type changes are
    serialized by the event lock (R40). Two concurrent venue creates both pass the check. The unique index then
    refuses the second insert.
  - `UnitOfWork` maps a unique violation **by constraint name** to a specific detail: "A venue
    with this name already exists." or "This event already has a ticket type with this name."
    Unknown constraints keep the 001 generic message. Both the check and the race give the same
    409 body.
  - `UnitOfWork` also maps `foreign_key_violation` to 409 (FR-225: a constraint violation is a
    conflict, never a 500). With the R40 locks this should not happen, so the mapping is a safety
    net.
- **Rationale**: A generated column keeps the rule in the database, so it holds even under races,
  and it stays out of Domain and of the audit `changes` (the interceptor skips shadow properties).
  Comparing with `lower()` matches the event title filter from 001.
- **Alternatives considered**: An expression index on `lower(name)` (EF Core cannot model it, so it
  would only exist as raw migration SQL that the model snapshot does not know about); `citext` or
  a nondeterministic ICU collation (an extension or collation dependency, and it changes how
  `LIKE` and sorting behave for that column); a `NormalizedName` property in Domain (persistence
  detail in the model, and it would show up as an audited change).

## R42. Reference data: countries, currencies, time zones (FR-201, FR-212)

- **Decision**:
  - **Countries**: Domain static class `CountryCodes` holds the ISO 3166-1 alpha-2 assigned codes
    (249). Input is trimmed and upper-cased (`de` → `DE`). Unknown → validation error.
  - **Currencies**: Domain static class `CurrencyCodes` maps each active ISO 4217 code to its
    minor units (`EUR` 2, `JPY` 0, `KWD` 3, …). Codes without minor units are excluded: funds,
    precious metals, `XDR`, and the test and "no currency" codes `XTS` and `XXX`. Input is
    trimmed and upper-cased.
  - **Time zones**: Application interface `ITimeZoneCatalog` with `TryGetCanonicalId(string input,
    out string id)`, implemented in Infrastructure with **NodaTime**'s embedded IANA database
    (`DateTimeZoneProviders.Tzdb`). The match ignores case, and the stored value is the
    database's spelling (`europe/berlin` → `Europe/Berlin`). Domain checks only that the value is
    1–64 characters. The service resolves the canonical ID before it calls the domain, and the
    request validator uses the same catalog, so both report the same `timeZone` error.
  - The tables are code, so they are versioned with the service. The NodaTime package version is
    the data version.
- **Rationale**: The Api runs with `InvariantGlobalization=true`, so `RegionInfo` cannot be relied
  on. The runtime image is `aspnet:10.0-noble-chiseled`, which has no `tzdata`, so
  `TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin")` would pass on developer machines and CI
  but fail in the container. NodaTime carries its own time zone data, so every environment
  behaves the same. Later features that show local times can use the same catalog. NodaTime is a
  plain library that replaces no Effective Answer, and it stays in Infrastructure (the
  constitution's Domain rule).
- **Alternatives considered**: `TimeZoneInfo` plus the `-extra` chiseled image (larger image, and the
  data comes from the OS); a hand-copied list of IANA names (goes stale, and nothing updates it);
  `RegionInfo` for countries (disabled by invariant globalization); currency minor units from
  `CultureInfo` (depends on culture data and does not follow ISO 4217).

## R43. Money: price and currency (FR-212, FR-215, edge case "decimal places")

- **Decision**:
  - The price is a `decimal` in C# and a JSON number in the API, with a `currency` code beside it.
    No floating point is used anywhere.
  - Rules (request validator and domain): 0 ≤ price ≤ 1 000 000, and the price must have no more
    decimal places than the currency's minor units. A value with trailing zeros is accepted
    (`10.500` EUR equals `10.50`). `10.005` EUR and `10.5` JPY are refused with `errors.price`.
  - The domain **normalizes the scale** to the currency's minor units (`25` → `25.00` EUR, `1500`
    → `1500` JPY). Responses and audit records therefore always show `25.00`.
  - Storage: PostgreSQL `numeric` without a fixed scale, so the normalized scale survives a round
    trip. This matters because the audit interceptor compares the stored and new values as text,
    and `25.000` against `25.00` would look like a change. Check constraint
    `ck_ticket_types_price_range` (`price >= 0 AND price <= 1000000 AND scale(price) <= 4`, to
    allow `CLF`/`UYW`). Currency is `char(3)` with `ck_ticket_types_currency_format` (`currency ~
    '^[A-Z]{3}$'`). Both are in Infrastructure configuration (`DAT-02`).
- **Rationale**: Prices are exact. Fixing the scale per currency means a price looks the same in
  the API, in the database and in audit records ("old price 25.00, new price 30.00", US4-3), and an
  unchanged price never counts as a change.
- **Alternatives considered**: Integer minor units (`2500`) in the API and storage (clients must
  know each currency's exponent, and audit changes would show `2500 → 3000`); `numeric(10,3)` with
  a fixed scale (EF Core reads `25.000`, so the scale must be fixed on every read, and the audit
  text no longer matches); prices as strings (not a number for clients, and every client needs
  its own parsing).

## R44. Event ↔ venue link (FR-208–FR-211, FR-223)

- **Decision**:
  - `Event.VenueId` (`Guid?`) plus a read-only `Venue` navigation. Column `events.venue_id uuid
    NULL` with FK `fk_events_venues_venue_id` → `venues.id` `ON DELETE SET NULL`, and index
    `ix_events_tenant_id_venue_id`.
  - Create and update requests get an optional `venueId`. `PUT` is a full replace, as in 001: a
    missing or `null` `venueId` means no venue. The service locks the venue (R40). If no venue
    of the caller's organizer has that ID, the result is 400 `errors.venueId` "Venue not found.",
    the same for an unknown and a foreign ID (US2-3).
  - `EventResponse` gets `venue`: `{ "id": "...", "name": "..." }`, or `null` when there is no
    venue. Get, list, create and update load it with `Include(e => e.Venue)` (an optional
    navigation, so the tenant filter on `Venue` needs no extra handling). No other event field
    changes (FR-209).
  - `GET /api/v1/events?venueId=<guid>` filters by venue. The `AllowedQueryParameters` list adds
    `venueId`.
  - FR-223 needs no code: `VenueId` is a scalar property of an `IAuditable` entity, so the 002
    interceptor already records `{ "field": "venueId", "oldValue": …, "newValue": … }` in
    `event.updated`.
  - `ON DELETE SET NULL` only affects soft-deleted events, because R45 refuses to delete a venue
    that a current event uses. Those deleted events then show no venue (spec edge case), and no
    audit record is written for them (they are deleted).
- **Rationale**: Existing clients that do not send `venueId` keep working for create. For update,
  full-replace semantics were already the 001 contract and are documented in the events contract
  delta. The extra response field is additive.
- **Alternatives considered**: `PATCH` semantics for `venueId` (would break 001's full-replace
  rule); a flat `venueId` plus `venueName` in the response (a nested object leaves room for more
  venue fields later, such as the time zone for the storefront); `ON DELETE RESTRICT` (a venue
  used only by deleted events could never be deleted, which contradicts the spec edge case).

## R45. Venue delete and capacity decrease (FR-206, FR-207, edge cases)

- **Decision**:
  - **Delete**: inside a transaction, lock the venue `FOR UPDATE`, then
    `IEventRepository.CountAtVenueAsync(venueId)`. This read goes through the normal filters, so
    deleted events are excluded. If any current event uses the venue → 409 "The venue is used by N
    current event(s) and can't be deleted." Otherwise delete the row (hard delete, `D05`).
    Delete takes no version (FR-207).
  - **Capacity decrease**: inside a transaction, lock the venue `FOR UPDATE`, check the version,
    then `IEventRepository.CountOverCapacityAsync(venueId, newCapacity)`: the number of current
    events at the venue whose summed ticket type quantities exceed the new capacity. If it is
    above 0 → 400 `errors.capacity` "N event(s) at this venue offer more tickets than the new
    capacity." `Venue.Update(...)` receives that count and throws, so the rule lives in Domain.
    Raising the capacity needs no count.
- **Rationale**: The spec gives deletion of a venue in use a 409 ("in use" is a state conflict) and
  lowering the capacity a 400 (a field rule). The locks from R40 make both safe against a
  concurrent event venue change or ticket type change.
- **Alternatives considered**: Refusing deletion with a database FK `RESTRICT` (it cannot tell
  deleted events from current ones, and the error would be generic).

## R46. Ticket type field and time rules (FR-212, FR-217, FR-219, edge cases)

- **Decision**:
  - Fields: `name` (trimmed, 1–100), `description` (≤ 1 000, blank → `null`), `price`, `currency`
    (R43), `quantity` (1–1 000 000), `salesStartsAt` and `salesEndsAt` (optional; with `Z` or an
    offset, through the strict binder and converter from 001 R5; stored as UTC microseconds).
  - Sales period rules: if both are set, end > start. `salesEndsAt` ≤ event `endsAt`. If only
    `salesStartsAt` is set, it must be before the event's `endsAt`, because the missing end
    counts as the event end and the period must not be empty. There is no rule about sales times
    in the past, since nothing is sold before feature 004.
  - "Event has ended" means event `endsAt` ≤ now (`TimeProvider`). Create, update and delete are
    then refused with 400 `errors.eventId` "The event has ended; its ticket types can't be
    changed." Get and list still work. The check runs under the event lock.
  - The event-level rules belong to the aggregate (R39) and report these field keys: limit →
    `errors.eventId` ("An event can have at most 50 ticket types."); currency → `errors.currency`
    ("All ticket types of this event use EUR."); capacity → `errors.quantity` ("The venue holds
    500 tickets and this event already offers 400; this change would offer 550."); sales end
    after event end → `errors.salesEndsAt`; event end moved before a sales end →
    `errors.endsAt` on the event update.
  - Event update: the 001 rules are unchanged, plus FR-210 (`errors.venueId` "The event offers
    800 tickets but the venue holds 500.") and FR-217.
- **Rationale**: Field keys use the request property the user would change, as in 001, so a UI can
  put each message next to its field. The capacity message gives the numbers FR-216 requires.
- **Alternatives considered**: A `422` status for business-rule failures (001 and 002 use 400 for
  all validation errors, including domain errors; `422` is kept for idempotency mismatches in
  004).

## R47. List endpoints (`API-09`, FR-204, FR-205, FR-218)

- **Decision**:
  - `GET /api/v1/venues`: `page`, `pageSize`, `name` (trimmed, case-insensitive contains, ≤ 200),
    `city` (case-insensitive exact match after trimming, ≤ 100), `country` (exact two-letter
    code, upper-cased), `sort` ∈ `name` (default), `city`, `createdAt`, with an optional `-`
    prefix. Tie-break by `id` ascending. Any other parameter → 400 (`AllowedQueryParameters`).
  - `GET /api/v1/events/{eventId}/ticket-types`: `page`, `pageSize`, `sort` ∈ `price` (default),
    `name`, `salesStartsAt`, `createdAt`, with an optional `-` prefix. Tie-break by `id`
    ascending. `null` sales starts sort last in ascending order and first in descending order
    (PostgreSQL's default). There are no filters, so any other parameter → 400.
  - The ticket type list's `meta` adds `ticketsOffered`: the event's total quantity across all its
    ticket types, independent of the page. `PagedResult<T>` gets an optional `Extra` dictionary
    (`IReadOnlyDictionary<string, object>`). `EnvelopeMeta` writes it as JSON extension data,
    so `meta` = `{ page, pageSize, totalCount, totalPages, ticketsOffered }`. Other lists are
    unchanged.
  - Repositories follow `EventRepository.SearchAsync`: count, `SkipWithin`, then page.
- **Rationale**: Same rules as the event list (R17), so the frontend's generated client and table
  components work the same way for all three lists. `ticketsOffered` lets the organizer portal show
  "400 of 500" without fetching every page.
- **Alternatives considered**: A separate `GET /events/{id}/ticket-summary` (an extra request for
  a number the list query already computes); adding `ticketsOffered` to `EventResponse` (every
  event read would need an aggregate query, and the shape of event responses must stay unchanged
  apart from the venue, FR-209).

## R48. Audit trail for the new items (`SEC-07`, FR-222, FR-223, SC-204)

- **Decision**:
  - `Venue` and `TicketType` implement `IAuditable` with item types `venue` and `ticket-type`, so
    the actions are `venue.created|updated|deleted` and `ticket-type.created|updated|deleted`.
    The 002 interceptor writes them in the same transaction, with nothing else to build.
  - Changed fields use the entity property names in camelCase, which are the API field names:
    `price`, `currency`, `quantity`, `salesStartsAt`, `capacity`, `timeZone`, and so on. Prices
    show the normalized scale (R43): `"oldValue": "25.00", "newValue": "30.00"`.
  - The audit list's `itemType` filter is already free text (≤ 50 characters), so `venue` and
    `ticket-type` work without a contract change. The OpenAPI description and the audit contract
    list the new values.
  - Soft-deleting an event writes only `event.deleted`, with no records for its ticket types,
    which stay in storage (spec edge case).
- **Rationale**: Price changes are a constitution-required audited action, and here they are
  covered by the same structural mechanism as events.
- **Alternatives considered**: A dedicated `ticket-type.price-changed` action (it duplicates the
  `price` change already in `ticket-type.updated`, and clients would query two actions).

## R49. Migration and sample data (FR-211, FR-225, FR-226, `DAT-03`, `DAT-05`, `DAT-06`, SC-205)

- **Decision**:
  - One additive migration `AddVenuesAndTicketTypes`: create `venues` and `ticket_types` with
    their PKs, FKs (both to `organizers`, `ticket_types.event_id` → `events` `NO ACTION`, EF Core `ClientCascade`), check
    constraints, generated columns and indexes. Add `events.venue_id` (nullable, no default) with
    its FK and index. Existing events keep every value and have `venue_id = NULL` (SC-205).
    Production does not apply it at startup (`DAT-03`, unchanged).
  - `MigrationTests` gets a case that applies migrations up to `AddOrganizersAndAuditTrail`,
    inserts events, applies `AddVenuesAndTicketTypes`, and checks that every event is unchanged
    with no venue.
  - Seeder (Development and Testing only, fixed IDs, inserts only what is missing): three venues
    for the default organizer (`Riverside Hall`, capacity 800, `Europe/Berlin`; `Blue Note Club`,
    capacity 150, `Europe/Amsterdam`; `City Park Grounds`, capacity 5 000, `Europe/Berlin`) and
    one for the second organizer. Each sample event gets a venue **only if it has none**, and two
    or three ticket types in EUR (for example `General admission` and `VIP`), within the venue's
    capacity, inserted only if their ID is missing. It runs in the default organizer's scope like
    the 002 seeder.
- **Rationale**: Same additive and idempotent rules as 001 and 002. With the seeded venues and
  ticket types, the quickstart and the later frontends have a sellable event right away.
- **Alternatives considered**: Assigning seeded venues by a data migration (it would run in
  Production too).

## R50. Testing approach (`TST-01`–`TST-05`, SC-201–SC-207)

- **Decision**:
  - **Unit (Domain)**: `VenueTests` (field rules, country and time zone normalization, capacity
    decrease with affected events), `TicketTypeTests` (price scale per currency, quantity, sales
    period), `EventTicketTypeTests` (aggregate rules: limit of 50, currency, name clash, capacity,
    ended event, sales end vs event end, venue change vs tickets offered, no change to the event
    version on a ticket type change), `CurrencyCodesTests`, `CountryCodesTests`.
  - **Unit (Application)**: `VenueService*Tests` and `TicketTypeService*Tests` with NSubstitute
    repositories and a fake `ITimeZoneCatalog`. They cover not found, version conflict, the
    transaction wrapper being used, and the lock order. Coverage on Domain + Application stays
    ≥ 80 %.
  - **Integration** (Testcontainers): `Venues/*Tests` and `TicketTypes/*Tests` (CRUD, validation,
    lists, 409s); `Events/EventVenueTests` (US2); `Security/RolePermissionTests` and
    `AuthorizationMatrixTests` extended. The matrix enumerates every endpoint, so the new
    operations are picked up automatically and the test fails if one is missing (SC-202).
    `TenantIsolationTests` extended for every new operation (SC-201); `Audit/AuditTrailTests`
    extended (one record per change, price old and new, venue change on the event record, none on
    refusal, SC-204); `Persistence/MigrationTests` (SC-205); `Persistence/DevDataSeederTests`
    (idempotent); `OpenApi/VenuesOpenApiTests` and `OpenApi/TicketTypesOpenApiTests`.
  - **Concurrency** (SC-203): `TicketTypes/CapacityConcurrencyTests`, 50 repetitions each of
    (a) two parallel creates that together exceed the capacity → one 201 and one 400 with the
    capacity message; (b) a parallel create and venue capacity decrease → the sum is always ≤ the
    capacity, and any refusal is a 400 capacity error; (c) a parallel event venue move and
    quantity increase. After each repetition the database sum is checked against the capacity.
  - **Performance** (SC-206, `Category=Performance`, local): 1 000 venues and 10 000 ticket types
    (200 events × 50) for one organizer; 200 requests each for venue list, venue get, ticket type
    list and ticket type get; p95 < 1 s.
  - **Usability** (SC-207): the quickstart creates a sellable event in 4 requests.
- **Rationale**: It reuses the 001/002 test infrastructure (one shared container, Respawn, `TestTokens`,
  `TestData`). Each spec scenario and success criterion maps to a named test class.
- **Alternatives considered**: None that differ from 001/002.

## R51. Documentation (`DEL-05`, `OPS-04`)

- **Decision**: ADR `0015-capacity-row-locks.md` (R40) and ADR
  `0016-reference-data-and-money.md` (R42, R43). `docs/architecture.md` gets the new modules and
  the lock order in the write path. The README gets the new permissions, routes and the NodaTime
  dependency. `docs/compliance-report.md` adds evidence for the items this feature exercises
  (`API-01`, `API-09`, `DAT-04`, `DAT-05`, `SEC-02`, `SEC-06`, `SEC-07`, `TST-04`), the new
  counts and coverage, and a "Verification results (feature 003)" section with SC-203 and
  SC-206.
- **Rationale**: `DEL-05` and `OPS-04` must stay current with every feature.
