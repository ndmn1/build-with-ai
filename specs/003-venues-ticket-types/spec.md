# Feature Specification: Venues and Ticket Types

**Feature Branch**: `003-venues-ticket-types`

**Created**: 2026-12-02

**Status**: Draft

**Input**: User description: "Feature 003: venues and ticket types (next planned feature in CLAUDE.md; no further description given)"

## Clarifications

### Session 2026-12-02

- Q: Should organizers still be able to create, change or delete an event's ticket types after that event has ended? → A: No. Refused with a validation error once the event has ended; allowed before and during the event.
- Q: When a ticket type of an event is created, changed or deleted, should the event's own version number change too? → A: No. The event's version changes only when the event's own fields change; ticket types have their own versions.
- Q: When two users make capacity changes on the same event or venue at the same moment and only one can succeed, which error should the other one always get? → A: Always the capacity validation error, stating the capacity and the tickets already offered.
- Q: What is the maximum number of ticket types one event can have? → A: 50 per event; adding a 51st is refused with a validation error.

## User Scenarios & Testing *(mandatory)*

Actors in this feature (as in feature 002):

- **Organizer (tenant)**: the business that runs events. Its venues and ticket types are completely separate from every other organizer's.
- **Organizer user**: a signed-in person working for one organizer, whose role decides what they may do (see FR-220).
- **Developer / operator**: builds, runs and supports the service.

Terms used in this spec:

- **Venue**: a place where an organizer holds events, with an address and a maximum number of attendees (capacity).
- **Ticket type**: a kind of ticket on sale for one event (for example "General admission" or "VIP"), with a price, the number of tickets offered and an optional sales period.
- **Tickets offered**: the sum of the quantities of all of an event's ticket types.

### User Story 1 - Organizers keep a list of their venues (Priority: P1)

An organizer user records the places where their organizer holds events: name, address, time zone and capacity. They can list, open, correct and remove venues. Each organizer sees only its own venues.

**Why this priority**: Venues are reused across many events and set the capacity that ticket sales must respect. Ticket types and event locations depend on them.

**Independent Test**: As a user who manages venues, create, fetch, list (with filters and sorting), update and delete venues; as a user of a second organizer, check that none of the first organizer's venues can be seen or changed.

**Acceptance Scenarios**:

1. **Given** a user allowed to manage venues, **When** they create a venue with a valid name, address, time zone and capacity, **Then** the venue is created, returned with its identifier and version, and its location is given in the response.
2. **Given** an organizer with venues, **When** a user lists venues, **Then** only that organizer's venues are returned page by page, sorted by name by default, with paging information.
3. **Given** a venue, **When** a user updates it with the version they last read, **Then** the change is saved and a new version is returned; **When** the version is stale, **Then** the response is "conflict" and nothing changes.
4. **Given** an organizer that already has a venue named "Main Hall", **When** a user creates or renames another venue to "main hall" (any letter case, surrounding spaces ignored), **Then** the response is "conflict".
5. **Given** a venue not used by any current event, **When** a user deletes it, **Then** it is removed permanently and later requests for it get "not found".
6. **Given** a venue that a current (not deleted) event takes place at, **When** a user deletes it, **Then** the response is "conflict", the venue is kept, and the error says it is in use.
7. **Given** invalid input (empty name, unknown country, unknown time zone, capacity of 0), **When** a user creates or updates a venue, **Then** the response is a validation error listing each invalid field.

---

### User Story 2 - Organizers say where each event takes place (Priority: P1)

When creating or editing an event, the organizer user chooses one of their organizer's venues. The event then shows its venue, and events can be listed by venue. An event may still have no venue while it is being planned.

**Why this priority**: Attendees and door staff need to know where an event is, and the venue's capacity limits how many tickets the event can offer (User Story 3).

**Independent Test**: Create an event with a venue, change its venue, remove its venue, and list events filtered by venue; try to attach another organizer's venue.

**Acceptance Scenarios**:

1. **Given** a venue of the user's organizer, **When** they create or update an event naming that venue, **Then** the event is saved with that venue, and fetching or listing the event shows the venue's identifier and name.
2. **Given** an event with a venue, **When** a user updates it with no venue, **Then** the event no longer has a venue.
3. **Given** a venue identifier that does not exist or belongs to another organizer, **When** a user creates or updates an event naming it, **Then** the response is the same validation error in both cases ("venue not found"), and nothing is saved.
4. **Given** events at different venues, **When** a user lists events filtered by one venue, **Then** only events at that venue are returned.
5. **Given** events created before this feature, **When** this feature is deployed, **Then** they still exist, unchanged, with no venue.
6. **Given** an event whose ticket types offer 800 tickets, **When** a user moves the event to a venue with capacity 500, **Then** the response is a validation error saying the event offers more tickets than the venue holds, and the event keeps its old venue.

---

### User Story 3 - Organizers define the tickets on sale for an event (Priority: P1)

For each event, an organizer user creates one or more ticket types, each with a name, an optional description, a price in a currency, how many tickets of that type are offered, and an optional period during which it is on sale. The service makes sure an event never offers more tickets than its venue holds.

**Why this priority**: Ticket types are what attendees will buy in feature 004. Without them nothing can be sold.

**Independent Test**: For one event, create, fetch, list, update and delete ticket types; check the rules on price, currency, quantity, sales period and venue capacity; check that ticket types of another organizer's event cannot be reached.

**Acceptance Scenarios**:

1. **Given** an event of the user's organizer, **When** they create a ticket type "General admission" priced 25.00 EUR with 300 tickets, **Then** it is created under that event and returned with its identifier and version.
2. **Given** an event with ticket types, **When** a user lists that event's ticket types, **Then** only that event's ticket types are returned page by page, cheapest first by default, with paging information.
3. **Given** an event at a venue with capacity 500 and ticket types offering 400 tickets, **When** a user adds a ticket type with 150 tickets or raises an existing quantity so the total exceeds 500, **Then** the response is a validation error stating the capacity and the tickets already offered, and nothing changes.
4. **Given** an event with no venue, **When** a user adds ticket types, **Then** they are accepted with no capacity limit beyond the per-type maximum; the capacity check applies once a venue is set (User Story 2, scenario 6).
5. **Given** an event whose ticket types are priced in EUR, **When** a user adds a ticket type priced in USD, **Then** the response is a validation error: all ticket types of one event use the same currency.
6. **Given** an event, **When** a user creates a ticket type whose sales period ends before it starts, or ends after the event ends, **Then** the response is a validation error.
7. **Given** an event that already has a ticket type named "VIP", **When** a user creates or renames another of its ticket types to "vip", **Then** the response is "conflict". A ticket type named "VIP" on a different event is allowed.
8. **Given** a ticket type, **When** a user updates it with a stale version, **Then** the response is "conflict" and nothing changes.
9. **Given** a ticket type, **When** a user deletes it, **Then** it is removed permanently and the event's tickets offered goes down by its quantity.
10. **Given** an event of another organizer, or a deleted event, **When** a user lists, creates, fetches, updates or deletes its ticket types, **Then** the response is "not found".
11. **Given** a ticket type of event A, **When** a user addresses it through event B (same organizer), **Then** the response is "not found".
12. **Given** an event whose end time has passed, **When** a user creates, updates or deletes one of its ticket types, **Then** the response is a validation error saying the event has ended, and nothing changes; listing and fetching its ticket types still work.

---

### User Story 4 - Roles, isolation and the audit trail cover venues and ticket types (Priority: P2)

The rules from feature 002 apply to the new data: only signed-in users can reach it, each organizer sees only its own, each role can do only what it is allowed, and every change, including every price change, leaves a permanent record.

**Why this priority**: Price changes are among the actions the project must audit, and venue and ticket data is organizer data that must never leak. The rules exist already; this story makes sure the new operations follow them.

**Independent Test**: Run the role, isolation and "not authenticated" checks for every new operation; create, update and delete a venue and a ticket type and check the audit records, including the old and new price.

**Acceptance Scenarios**:

1. **Given** each role in FR-220, **When** it calls every venue and ticket type operation, **Then** the outcome matches the role table.
2. **Given** every new operation, **When** the automated tests run, **Then** each is checked for "not authenticated" without a credential, "forbidden" without the needed permission, and "not found" for another organizer's venue, event or ticket type.
3. **Given** a user who changes a ticket type's price from 25.00 EUR to 30.00 EUR, **When** the change is saved, **Then** exactly one audit record "ticket type updated" exists with the old and new price, the actor, the time and the correlation identifier.
4. **Given** venue and ticket type creates, updates and deletes, and an event whose venue is changed, **When** each succeeds, **Then** each writes exactly one audit record in the same all-or-nothing step; a refused or failed change writes none.
5. **Given** an organizer administrator, **When** they filter the audit list by item type "venue" or "ticket type" and an item identifier, **Then** they see that item's full history, even after the item was deleted.

---

### Edge Cases

- Venue and ticket type names are trimmed before validation and before the uniqueness check; names differing only in letter case count as the same.
- Two users create venues with the same name at the same moment: one succeeds, the other gets "conflict".
- Two users add ticket types to the same event at the same moment and together would exceed the venue's capacity: at most one succeeds; the other always gets the capacity validation error (stating the capacity and the tickets already offered), never "conflict", and the capacity is never exceeded.
- One user lowers a venue's capacity while another adds a ticket type to an event at that venue: the capacity rule still holds after both finish.
- Lowering a venue's capacity below the tickets offered by any current event at that venue is refused with a validation error naming how many events are affected; raising it is always allowed. When the lowering loses a race (FR-216), it gets this same error, not "conflict". For a venue change, this is the "capacity validation error" of Clarification Q3.
- Moving an event's end earlier than the end of any of its ticket types' sales periods (or, for a ticket type with only a sales start, to or before that start) is refused with a validation error; the organizer shortens the sales period first.
- A ticket type with no sales period is on sale from creation until the event ends; one with only a start or only an end uses the event end or "now" for the missing side. Whether tickets can actually be bought is decided in feature 004.
- A user editing an event and another user changing that event's ticket types at the same time do not conflict: ticket type changes leave the event's version unchanged (FR-213). The capacity rule (FR-216) is still enforced.
- An event that already has 50 ticket types refuses another one with a validation error; deleting one makes room again.
- Once an event has ended, its ticket types are read-only: create, update and delete are refused with a validation error (FR-219). An event that has started but not ended can still have its ticket types changed.
- A price of 0 is allowed (free tickets). A price with more decimal places than the currency allows (for example 10.005 EUR, or 10.5 JPY) is a validation error.
- An event with ticket types can have its venue removed; the capacity check then no longer applies until a venue is set again.
- Deleting an event (soft delete) makes its ticket types unreachable ("not found") but does not delete them or write audit records for them; they remain in storage with the deleted event.
- A venue used only by deleted events can be deleted; those deleted events then show no venue if they are ever looked at by operators.
- A venue's time zone is used to show event times in local time in later features; event start and end are still stored and returned as moments in UTC, as in feature 001.
- An update that changes nothing still creates a new version and an "updated" audit record with an empty list of changed fields, as for events.
- A ticket-type or venue list page beyond the last page returns an empty list with correct paging information.

## Requirements *(mandatory)*

### Functional Requirements

**Venues**

- **FR-201**: Users with "manage venues" MUST be able to create a venue with: name (required, 1–200 characters after trimming), address line 1 (required, up to 200 characters), address line 2 (optional, up to 200), city (required, up to 100), region or state (optional, up to 100), postal code (optional, up to 20), country (required, a two-letter country code from the international standard list), time zone (required, a recognised time-zone name such as "Europe/Berlin") and capacity (required, whole number from 1 to 1,000,000).
- **FR-202**: Each venue MUST belong to the current organizer, taken only from the verified credential, and MUST be subject to the same automatic organizer restriction as events. Another organizer's venue MUST behave as "not found".
- **FR-203**: Venue names MUST be unique within an organizer, ignoring letter case and surrounding spaces. A duplicate on create or update MUST be refused with "conflict", including when two requests race.
- **FR-204**: Users with "view venues" MUST be able to fetch one venue (all fields from FR-201 plus identifier, version, and created and updated time and actor) and list venues page by page (default page size 20, maximum 100, paging information in `meta`).
- **FR-205**: The venue list MUST support filtering by name text (case-insensitive contains), city and country, and sorting by name, city or created time, ascending or descending. The default order is name ascending. Every order MUST break ties by identifier. Any other filter or sort field MUST be rejected with a validation error.
- **FR-206**: Users with "manage venues" MUST be able to update every venue field by supplying the version they last read; a stale version MUST be refused with "conflict" and nothing saved. Lowering the capacity below the tickets offered by any current event at that venue MUST be refused with a validation error.
- **FR-207**: Users with "manage venues" MUST be able to delete a venue. Deletion is permanent. Deleting a venue that any current (not deleted) event takes place at MUST be refused with "conflict" and an explanation that the venue is in use. Deleting needs no version, as for events.

**Event location**

- **FR-208**: Users with "manage events" MUST be able to set, change or remove an event's venue when creating or updating the event. The venue MUST be one of the current organizer's venues; a venue that does not exist or belongs to another organizer MUST produce the same validation error.
- **FR-209**: Event responses MUST additionally include the venue's identifier and name, or show that the event has no venue. The event list MUST additionally support filtering by venue. All other event fields, rules and response shapes from features 001 and 002 MUST stay unchanged.
- **FR-210**: Setting or changing an event's venue MUST be refused with a validation error if the event's tickets offered exceed the new venue's capacity.
- **FR-211**: Events that existed before this feature MUST be kept unchanged, with no venue, when it is deployed.

**Ticket types**

- **FR-212**: Users with "manage ticket types" MUST be able to create ticket types for an event of the current organizer with: name (required, 1–100 characters after trimming), description (optional, up to 1,000 characters), price (required, from 0 to 1,000,000, with no more decimal places than the currency allows), currency (required, a three-letter currency code from the international standard list), quantity offered (required, whole number from 1 to 1,000,000) and an optional sales period (sales start and sales end, each a moment with an explicit offset or in UTC, returned in UTC).
- **FR-213**: Every ticket type MUST belong to exactly one event and, through it, to that event's organizer. Creating, updating or deleting a ticket type MUST NOT change the event's version or its updated time and actor. An event MUST have at most 50 ticket types; creating a 51st MUST be refused with a validation error stating the limit. Ticket types MUST be reached only through their event: a ticket type addressed through another event, an event of another organizer, or a deleted event MUST behave as "not found".
- **FR-214**: Ticket type names MUST be unique within an event, ignoring letter case and surrounding spaces; a duplicate MUST be refused with "conflict".
- **FR-215**: All ticket types of one event MUST use the same currency. A ticket type in a different currency MUST be refused with a validation error. Once the event's last ticket type is deleted, any currency may be used again.
- **FR-216**: When an event has a venue, the event's tickets offered MUST never exceed the venue's capacity. Creating a ticket type or raising its quantity beyond that MUST be refused with a validation error that states the capacity and the tickets already offered. This rule MUST hold when several users change the same event, its venue, or the venue's capacity at the same time; a request refused because of such a race MUST get the same capacity validation error it would get without the race, not "conflict".
- **FR-217**: A sales period's end MUST be strictly after its start, and MUST NOT be after the event's end. Moving an event's end earlier than any of its ticket types' sales end, or to or before the sales start of a ticket type that has no sales end, MUST be refused with a validation error.
- **FR-218**: Users with "view ticket types" MUST be able to fetch one ticket type (all fields from FR-212 plus identifier, event identifier, version, and created and updated time and actor) and list one event's ticket types page by page (default page size 20, maximum 100, paging information in `meta`), with sorting by price, name, sales start or created time, ascending or descending. The default order is price ascending. Every order MUST break ties by identifier. Any other sort or filter field MUST be rejected with a validation error. The list's `meta` MUST also give the event's total tickets offered.
- **FR-219**: Users with "manage ticket types" MUST be able to update every ticket type field by supplying the version they last read (a stale version MUST be refused with "conflict"), and to delete a ticket type permanently without a version. Rules FR-214 to FR-217 apply to every update. Creating, updating or deleting a ticket type of an event whose end time has passed MUST be refused with a validation error; changes before and during the event are allowed.

**Permissions**

- **FR-220**: This feature MUST add the permissions "view venues", "manage venues", "view ticket types" and "manage ticket types" to the permission list from feature 002, and extend the role table in the same single place:

  | Role | View venues | Manage venues | View ticket types | Manage ticket types |
  |---|---|---|---|---|
  | Organizer administrator | Yes | Yes | Yes | Yes |
  | Event manager | Yes | Yes | Yes | Yes |
  | Door staff | Yes | No | Yes | No |

  Permissions from feature 002 are unchanged. Setting an event's venue needs "manage events" (FR-208); the venue itself only needs to be one of the organizer's.
- **FR-221**: The order of checks from feature 002 MUST apply to every new operation: authentication ("not authenticated"), then permission ("forbidden"), then organizer ownership ("not found"). Automated tests MUST check all three for every new operation.

**Audit trail**

- **FR-222**: Creating, updating and deleting a venue or a ticket type MUST each write one audit record (item type "venue" or "ticket type"), with the same content, all-or-nothing saving and append-only protection as event records in feature 002. Update records MUST list the changed fields with old and new values, so every price, currency and quantity change is visible. The audit list MUST accept "venue" and "ticket type" as item-type filters.
- **FR-223**: Changing an event's venue MUST appear in the "event updated" audit record as a changed field with the old and new venue identifiers.

**General**

- **FR-224**: Venues and ticket types MUST follow the reference pattern set by events: create returns "created" with the new item's location; delete returns "no content"; reads change nothing; each item has a time-ordered identifier, automatically recorded created and updated time and actor, and a version that changes on every save; responses use dedicated outward-facing shapes and the standard success envelope and error format.
- **FR-225**: All new data constraints (required fields, maximum lengths, uniqueness, links between ticket types, events and venues) MUST be created through versioned schema changes, and a constraint violation MUST produce "conflict" rather than an unexpected failure.
- **FR-226**: Development sample data MUST include venues and ticket types for the sample events, loadable repeatedly without duplicates, only in development and test environments.

### Key Entities

- **Venue**: A place owned by one organizer. Attributes: identifier, organizer, name (unique within the organizer), address (two lines, city, region, postal code, country), time zone, capacity, version, created and updated time and actor. Removed permanently when deleted. One venue hosts many events.
- **Ticket type**: A kind of ticket on sale for one event. Attributes: identifier, event (and through it the organizer), name (unique within the event), description, price and currency, quantity offered, optional sales start and end, version, created and updated time and actor. Removed permanently when deleted. Feature 004 sells tickets against it.
- **Event** (from features 001 and 002): gains an optional venue. Its tickets offered (sum of its ticket types' quantities) must fit its venue's capacity.
- **Audit record** (from feature 002): gains the item types "venue" and "ticket type".
- **Permission** (from feature 002): gains "view venues", "manage venues", "view ticket types" and "manage ticket types".

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-201**: In automated tests with two organizers, 0 venues or ticket types of one organizer are visible to, countable by, or changeable by the other, across every new operation.
- **SC-202**: 100% of new operations are covered by automated tests for "not authenticated", "forbidden" and "other organizer's item → not found".
- **SC-203**: In automated tests, including 50 repetitions of concurrent ticket-type additions and capacity changes for one event and venue, an event's tickets offered never exceeds its venue's capacity (0 violations), and every refused request gets the capacity validation error.
- **SC-204**: 100% of successful venue and ticket type creates, updates and deletes have exactly one matching audit record, and 100% of price changes show the old and new price.
- **SC-205**: 0 events are lost or changed by deploying this feature.
- **SC-206**: With 1,000 venues and 10,000 ticket types stored for one organizer, 95% of venue list, venue fetch, ticket type list and ticket type fetch requests complete in under 1 second on a developer machine (the feature 001 target).
- **SC-207**: An organizer user can set up a sellable event (a venue, an event at that venue and two ticket types) with 4 requests, without needing to know anything beyond the API documentation page.

## Assumptions

- **General admission only.** Capacity is a single number per venue. Seat maps, sections and reserved seats are out of scope; "seat concurrency" in feature 004 means not selling more tickets than offered.
- **One currency per event**, chosen by its first ticket type, so a future order holds one currency. The service does not convert currencies or keep exchange rates.
- **Prices exclude taxes and fees.** Tax and fee rules, discounts, promo codes and tiered or time-based pricing are out of scope.
- **Ticket types are always edited directly in this feature.** Feature 004 adds the rules that depend on sales (for example, quantity cannot drop below tickets sold, a ticket type with sales cannot be deleted, per-order limits). Nothing is sold yet, so this feature has no such rules.
- **Venues are hard-deleted** and ticket types are hard-deleted, per the project's per-entity delete strategy (soft delete only for events and orders). Their audit history remains.
- **Event times stay in UTC.** The venue's time zone is stored for display by later features (storefront, check-in app) and does not change how event times are stored or returned.
- **Ticket types are managed within their event**, not as a separate organizer-wide catalogue.
- **Event managers can change prices.** Organizers that want tighter control can give fewer users the event manager role; finer price-change permissions can be added later.
- **No public access yet.** Attendee-facing browsing of venues and ticket types comes with the public event feed and the storefront (feature 009).
- **Checklist items exercised**: `API-01` (new resources follow the events pattern), `API-09`, `DAT-04`, `DAT-05`, `SEC-02`, `SEC-06`, `SEC-07` (price changes are among the required audited actions), `TST-04` for the new operations. No new checklist item is completed only by this feature.
- **Out of scope**: orders, tickets, payments, check-ins (features 004–006), event publication status, venue images and maps (object storage is Phase 2), and caching of venue or ticket data (Phase 2).
