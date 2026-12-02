# 0015. Row locks in a fixed order for the venue capacity rule

- Status: Accepted
- Date: 2026-12-02
- Feature: 003-venues-ticket-types
- Related: R39, R40, R44, R45; DAT-01, DAT-04, SEC-06; FR-206, FR-210, FR-216, SC-203; clarifications Q2, Q3

## Context

An event's ticket types may together offer no more tickets than its venue holds (FR-216). The rule
compares a sum over many `ticket_types` rows with one `venues` row, and four kinds of writes can break
it: adding or raising a ticket type, moving an event to a smaller venue, and lowering a venue's
capacity. A check constraint can't express it, and the optimistic `version` (`DAT-04`) protects single
rows only. Two more requirements narrow the options: a ticket type change must not change the event's
version (clarification Q2), and the loser of a race must get the same capacity validation error (400)
it would get without the race, never 409 (clarification Q3).

## Decision

- `IUnitOfWork.ExecuteInTransactionAsync` runs a write in one read-committed transaction; any exception
  rolls back the change and its audit records together.
- Each capacity-relevant write takes row locks first, in one global order, and only then loads and
  checks the state:

  | Operation | Locks, in order |
  |---|---|
  | Ticket type create / update / delete | event `FOR UPDATE` → its venue `FOR SHARE` (if any) |
  | Event update | event `FOR UPDATE` → new venue `FOR SHARE` (if any) |
  | Event create with a venue | venue `FOR SHARE` |
  | Venue update, venue delete | venue `FOR UPDATE` (events are only read) |
  | Event delete (soft) | unchanged from 001 (versioned `UPDATE`) |

- The event lock returns the locked row's `venue_id`, so the venue is locked before anything is loaded.
  Loading the event with its venue first would keep a capacity value read before a concurrent capacity
  decrease committed, because the change tracker doesn't refresh tracked entities.
- `Event` is the aggregate root of its ticket types and checks every cross-row rule (limit of 50, one
  currency, unique names, sales end ≤ event end, ended event, capacity) on the state loaded under the
  locks. `EventRepository.Update` marks only the event entry modified, so the loaded venue and ticket
  types are never written by accident.
- The lock SQL is raw (`SELECT … FOR UPDATE` / `FOR SHARE`) because EF Core can't express locking
  clauses. It doesn't go through the named `Tenant` query filter, so it names `tenant_id` (and, for
  events, `is_deleted = false`) itself and returns only existence and the venue ID. This is the one
  reviewed filter bypass recorded in plan.md Complexity Tracking. The repositories refuse to take a
  lock outside a transaction.
- The optimistic `version` still decides 409 for stale edits; the locks only serialize writers.

## Alternatives considered

- `SERIALIZABLE` isolation with retries: provider-neutral, but under the SC-203 load retries can run
  out, and the loser would need extra handling to report the capacity error instead of 409.
- Bumping the event's version on every ticket type change, so the optimistic token serializes them:
  ruled out by clarification Q2, and the loser would get 409.
- PostgreSQL advisory locks keyed by ID: they work, but live outside the rows they protect and need a
  key scheme.
- A trigger that checks the sum: business logic in SQL, provider-specific, and its error is hard to map
  to the field message FR-216 requires.

## Consequences

Positive:

- The capacity rule holds under concurrency, and a lost race returns the normal 400 with the numbers
  (`CapacityConcurrencyTests`, 50 repetitions per scenario).
- The order has no cycles, so these writes can't deadlock each other. The shared venue lock lets
  changes to different events at the same venue run in parallel.
- Every rule stays in the domain and is unit tested; the service only locks and loads.

Negative / trade-offs:

- Writers to the same event, or a capacity change and writers at the same venue, wait for each other
  for one short transaction.
- The raw lock SQL is PostgreSQL-specific (`DAT-02`: Infrastructure only); another provider needs its
  own locking clause.
- A new write path that affects capacity must follow the lock order; the table above is the reference.

## Implementation

- [UnitOfWork.cs](../../backend/src/Acme.Ticketing.Infrastructure/Persistence/Repositories/UnitOfWork.cs) (transaction wrapper, constraint mapping)
- [EventRepository.cs](../../backend/src/Acme.Ticketing.Infrastructure/Persistence/Repositories/EventRepository.cs), [VenueRepository.cs](../../backend/src/Acme.Ticketing.Infrastructure/Persistence/Repositories/VenueRepository.cs), [RowLocks.cs](../../backend/src/Acme.Ticketing.Infrastructure/Persistence/Repositories/RowLocks.cs)
- [Event.cs](../../backend/src/Acme.Ticketing.Domain/Events/Event.cs) (aggregate rules), [Venue.cs](../../backend/src/Acme.Ticketing.Domain/Venues/Venue.cs) (capacity decrease)
- [EventService.cs](../../backend/src/Acme.Ticketing.Application/Events/EventService.cs), [TicketTypeService.cs](../../backend/src/Acme.Ticketing.Application/TicketTypes/TicketTypeService.cs), [VenueService.cs](../../backend/src/Acme.Ticketing.Application/Venues/VenueService.cs)
- [CapacityConcurrencyTests.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/TicketTypes/CapacityConcurrencyTests.cs), [TenantIsolationTests.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/Security/TenantIsolationTests.cs), [EventTicketTypeTests.cs](../../backend/tests/Acme.Ticketing.UnitTests/Domain/Events/EventTicketTypeTests.cs)
