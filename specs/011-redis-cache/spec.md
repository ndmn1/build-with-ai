# Feature Specification: Read Cache for Venues, Ticket Types and Events

**Feature Branch**: `011-redis-cache`

**Created**: 2026-12-05

**Status**: Draft

**Input**: User description: "Redis cache for INT-04: cache the venue, ticket type and event reads behind an application interface, with tenant-scoped keys, invalidation on every write, and a fallback to the database when the cache is unavailable"

## Clarifications

### Session 2026-12-05

- Q: When the cache setting isn't given at all, should the cache be on or off by default? → A: Off by default. The cache is used only when it is switched on and its connection details are set; local development turns it on through `.env.example` and Docker Compose.

## User Scenarios & Testing *(mandatory)*

Actors in this feature:

- **Organizer user** (administrator, event manager): works in the organizer portal (feature 008) and through the API. They read venues, ticket types and events all day and change them now and then. They need what they read to be correct, and what they just saved to show at once.
- **Attendee**: browses events and ticket types in the storefront (feature 009). They never see the cache; they see pages that open quickly, also when many people browse the same event.
- **Developer / operator**: builds, runs and supports the service. They need the cache to be safe to switch on, safe to lose, and visible in logs and metrics.

Terms used in this spec:

- **Cached read**: a read of one venue, one ticket type or one event, or a list of them, whose answer may come from a fast shared store instead of the database.
- **Cache**: the fast shared store that keeps answers of cached reads for a short time. It is shared by all running copies of the service. It is an optimization only: the database is always the source of truth.
- **Write**: any create, update or delete of a venue, a ticket type or an event, and any other change that alters what a cached read shows (see FR-1106).
- **Live figures**: the numbers of a ticket type that change through orders and through time, not through edits of the ticket type: tickets sold, tickets held and tickets available (features 003 and 004).
- **Fallback**: answering from the database because the cache cannot be reached or does not answer in time.

This feature changes no endpoint, field, status code or error. It is invisible to callers except for speed, and for the operator-facing settings, logs and metrics it adds.

### User Story 1 - Repeated reads are served from the cache (Priority: P1)

An organizer user (or an attendee, through the storefront) opens the same venue, ticket type or event, or the same list, again and again. The first read goes to the database and keeps its answer in the cache for a short time. The reads after it, from any copy of the service, are answered from the cache with exactly the same content the database would give. Each organizer's answers are kept apart: one organizer never receives an answer kept for another.

**Why this priority**: This is the reason for the feature. Event pages are read far more often than they are changed, and a busy event on sale day multiplies reads. Without it, every read costs a database round trip and the database becomes the limit of the service. Every other story constrains this one: they make it safe.

**Independent Test**: Read the same event twice and check that the second read does not query the database (observable through a metric of hits and misses and through a database call count in tests) and returns the same response body. Repeat for a venue, a ticket type and a list of each.

**Acceptance Scenarios**:

1. **Given** an event that no one has read lately, **When** an organizer user reads it twice, **Then** both answers have identical content, the first is counted as a miss and the second as a hit, and the database is queried once.
2. **Given** organizers A and B, each with a venue, **When** each reads their own venue and A then tries to read B's venue by its ID, **Then** A gets the same "not found" answer as without the cache, and no answer kept for B is ever given to A.
3. **Given** a list of events with a filter, a sort order and a page, **When** the same list is read again with the same filter, sort and page, **Then** it is answered from the cache; **When** any of those differ, **Then** it is a separate answer and never the one kept for the other.
4. **Given** a cached answer, **When** its time to live (FR-1104) has passed, **Then** the next read goes to the database and keeps a fresh answer.
5. **Given** two copies of the service running, **When** one copy has read an event, **Then** the other copy answers the next read of that event from the cache too.
6. **Given** a caller without permission to read events, or from a suspended organizer, **When** they read an event that is in the cache, **Then** the answer is the usual "forbidden", and nothing from the cache is returned (permission and organizer checks always come before the cache).

---

### User Story 2 - What was just saved is what is read next (Priority: P1)

An organizer user renames an event, lowers a ticket price, closes a venue or deletes a ticket type. From the moment the service has answered the write, every read from every copy of the service shows the new state: the changed item, and every list or other item whose content depends on it. No one is shown the old price, the old name or a deleted item, not even for the remaining time to live of the old answer.

**Why this priority**: A fast answer that is wrong is worse than a slow one. A price shown that is not the price charged, or a deleted event still on sale, damages trust and money. Invalidation on every write is the requirement the project sets for any cache (`INT-04`), and it is as important as the cache itself.

**Independent Test**: Read an event (so it is cached), update it, read it again from the same copy and from a second copy, and check the new content. Repeat for create (appears in lists) and delete (disappears from lists and reads) of a venue, a ticket type and an event.

**Acceptance Scenarios**:

1. **Given** a cached event, **When** an organizer user updates its title, **Then** the next read returns the new title and the new version number, and an update that sends the old version number is refused as before.
2. **Given** a cached list of events, **When** an event is created, updated or deleted, **Then** the next read of the list reflects it (the new event appears, a changed title shows, a deleted event is gone, and the total count is right).
3. **Given** a cached event that shows its venue's name, **When** the venue is renamed, **Then** the next read of the event shows the new venue name.
4. **Given** a cached venue that no current event uses, **When** it is deleted, **Then** the next read of the venue and of the venue list shows it gone. **Given** a venue that a current event uses, **When** its delete is refused as a conflict, **Then** the venue and the event still read as before. **Given** that event is then deleted and the venue is deleted after it, **Then** the venue reads as "not found".
5. **Given** cached ticket types of an event, **When** an organizer user changes the price, creates a ticket type, or deletes one, **Then** the next read of the item and of the event's ticket type list shows the change, including the total tickets offered in the list.
6. **Given** an event is deleted, **When** anyone reads the event, its ticket types or the list of ticket types, **Then** they get "not found" (or an empty answer where the list is of events), never kept answers.
7. **Given** a write that is refused (validation error, version conflict, conflict because tickets were sold) or that fails, **When** the item is read, **Then** the answer is the unchanged item, whether or not it was cached before.
8. **Given** one read is in progress while a write to the same item finishes, **When** that read ends, **Then** it does not keep its old answer in the cache in place of the invalidated one; the next read shows the new state.

---

### User Story 3 - The service keeps working when the cache does not (Priority: P1)

The cache is stopped, unreachable, full, slow or returns errors. Reads and writes carry on, answered from the database as they were before this feature, with no error shown to callers and with no noticeable delay beyond a small, fixed limit. The failure is visible to the operator in logs and metrics. When the cache returns, it is used again without a restart, and it never shows an answer older than a write that happened while it was away.

**Why this priority**: A cache that can take the service down is a new single point of failure, the opposite of its purpose. The project requires that the cache is an adapter that can fail safely. Correctness after recovery is the part that is easy to get wrong, so it is a priority-1 requirement and not a refinement.

**Independent Test**: Stop the cache, call each read and write and check normal answers and normal status codes; check the fallback is counted and logged; start the cache again and check that reads use it again and that something written during the outage is read correctly.

**Acceptance Scenarios**:

1. **Given** the cache is stopped, **When** any cached read is made, **Then** the answer is the same as the database gives, with the usual status code, and the fallback is counted and logged once per failure event (not once per request in a flood).
2. **Given** the cache answers slower than the limit in FR-1109, **When** a cached read is made, **Then** the service stops waiting at that limit and answers from the database.
3. **Given** the cache is stopped, **When** an organizer user creates, updates or deletes an item, **Then** the write succeeds exactly as without the cache; it is not refused or delayed because invalidation could not be done.
4. **Given** the cache was stopped, an event was updated during that time, and the cache then returns, **When** the event is read, **Then** the new content is returned and the old answer kept before the outage is never shown.
5. **Given** the cache keeps failing, **When** many reads arrive, **Then** the service does not pay the waiting limit on every one of them: it stops calling the cache for a short while and tries again later, and recovers on its own when the cache answers.
6. **Given** the cache setting is switched off or not given (it is off by default), or no cache is set up (for example in a development copy), **When** the service starts, **Then** it starts and behaves exactly as it did before this feature, with no warning flood and no behaviour difference visible to callers.
7. **Given** the cache returns an answer that cannot be read (damaged, or written by an older version of the service), **When** it is read, **Then** the answer is ignored, replaced from the database, and counted as a fallback.

---

### User Story 4 - Operators can see and tune the cache (Priority: P2)

An operator sees how well the cache works and what it does when it fails: hits, misses, fallbacks and invalidations, per kind of item. They set the time to live and switch the cache on or off with settings, without changing code. A wrong setting stops the service at start with a message naming the setting. Local development runs the cache in the same Docker Compose setup as the database.

**Why this priority**: The cache is safe without this story, but an operator cannot trust or tune what they cannot see. It also completes the checklist item (`INT-04`) and the project's observability and configuration rules.

**Independent Test**: Make reads, a write and a forced failure; check the metrics and log lines. Set a bad time to live and check the start failure names the setting. Start the local Compose setup and check the service reaches the cache.

**Acceptance Scenarios**:

1. **Given** reads and writes have taken place, **When** the operator looks at the service's metrics, **Then** they find hits, misses, fallbacks and invalidations counted per kind of item (venue, ticket type, event), and no organizer identifier, user identifier or cached content appears in any metric label.
2. **Given** the cache fails, **When** the operator looks at the logs, **Then** a warning names the kind of failure and the correlation identifier of the request where there is one, and includes no cached content and no connection secret.
3. **Given** a time to live, waiting limit or other numeric cache setting that is zero, negative, outside its range or not a number, **When** the service starts with the cache on, **Then** it stops with a message naming the setting, as other settings do. (A setting that is not given uses its default, FR-1118.)
4. **Given** the cache's connection details, **When** the service is configured, **Then** they are treated like the other secrets: supplied from outside the code, never logged, never in the repository.
5. **Given** a fresh clone, **When** the developer follows the README, **Then** the local setup starts the cache with the database, and the README explains the cache settings, how to switch it off, and how to see its effect.

---

### Edge Cases

- **Ticket type live figures.** Tickets held, sold and available change when orders are placed, paid, cancelled or refunded, and when a hold ends by time alone with no request. These figures MUST never be served from an old answer (FR-1107): a cached ticket type shows its edited fields from the cache and its live figures from the current state.
- **Hold expiry and other changes without a request.** Anything that changes what a read shows without a write through the API (order hold expiry, background jobs) is either a live figure or MUST invalidate like a write.
- **Writes through other paths.** Seed data for development, background jobs and order processing that change ticket types, events or venues invalidate the cache the same way as API writes.
- **Failed invalidation.** A write whose invalidation could not reach the cache still succeeds, and the old answers MUST NOT come back into use when the cache returns (see User Story 3, scenario 4). See FR-1111 for the two stated bounds.
- **A cached "not found".** An item that does not exist is not kept as "not found" in the cache, or if it is, it is invalidated when the item is created; a newly created item is always readable at once.
- **Same ID for different organizers.** Two organizers can never share an answer, even if they happen to hold items with the same ID or the same list filter.
- **Deleted organizer data or suspension.** Suspending or reactivating an organizer does not return cached answers while suspended (FR-1103), and changes no data.
- **Large lists and pages.** Lists are kept per page, filter and sort. A list is never kept for a page size beyond what the endpoint allows.
- **Version changes of the service.** After a deployment that changes the shape of a response, answers kept by the older version are not used (they are ignored and replaced), so a rollout never shows a mix of shapes.
- **Cache full or evicting.** If the cache drops entries early, reads fall back to the database; nothing else changes.
- **Clock differences between copies.** Expiry is decided by the cache, not by comparing clocks of service copies.
- **Many copies reading the same missing answer at once.** Reads that arrive together for the same unkept answer do not all hit the database: the number of database reads for one answer after a miss is bounded (FR-1110).
- **Sensitive content.** Venue, ticket type and event reads hold no payment data, no personal data of attendees and no credentials. Order, ticket and check-in reads are not cached.

## Requirements *(mandatory)*

### Functional Requirements

**What is cached, and how it is kept**

- **FR-1101**: The service MUST answer the following reads from the cache when an answer is kept, and from the database otherwise, keeping the database answer for next time: read one venue, list venues, read one ticket type, list the ticket types of an event, read one event, list events. Every answer MUST have the same content, status code and shape as without the cache.
- **FR-1102**: The service MUST NOT cache anything else: no order, ticket, check-in, attendance, audit, idempotency, identity or authorization data, and no answer to a request that fails (validation errors, "not found", "forbidden", server errors).
- **FR-1103**: Every permission check, organizer status check (unknown or suspended organizer) and request validation MUST happen before the cache is consulted, so a caller who is not allowed to read an item never gets it from the cache.
- **FR-1104**: Every kept answer MUST expire after an explicit time to live that is set in the service's settings (default 5 minutes) and applies to all kept answers; no answer is kept without an expiry.
- **FR-1105**: The service MUST keep and look up answers under a key that always starts with the organizer's identifier taken from the validated credential (never from a request header or the request body), followed by the module, the kind of item and the item's ID or, for lists, a stable form of the request's filter, sort and page. Two requests that mean different things MUST never share a key, and a list read MUST never be answered with an answer kept for another organizer.
- **FR-1106**: A write MUST invalidate every kept answer whose content it can change, so that the next read of each is answered from the database. This includes: the item itself; every list that can contain it; for an event, its ticket type list and answers that show it; for a venue, every event that shows that venue; for a ticket type, the event's ticket type list and the totals in it; and for a delete, everything that shows the deleted item. Writes made by jobs, order processing and seed data MUST invalidate in the same way as writes through the API.
- **FR-1107**: Live figures of ticket types (tickets sold, held and available, and anything computed from them) MUST NOT be served from kept answers: they are always read at the time of the request, whatever the state of the cache.
- **FR-1108**: A cached read MUST NOT change what a write sees: updates, deletes, order placing and every other operation that reads in order to change something MUST read from the database (so version checks, locks and ticket counts are never decided on a kept answer).

**Failure and recovery**

- **FR-1109**: The service MUST wait for the cache no longer than a fixed limit (default 200 milliseconds per operation, set in settings) and then answer from the database. A cache failure MUST never produce an error for the caller, a different status code, or a refused write.
- **FR-1110**: After repeated failures the service MUST stop calling the cache for a short period and try again afterwards, so that an unavailable cache costs the waiting limit once per period and not once per request. The service MUST also limit how many database reads one unkept answer causes when many reads for it arrive at once.
- **FR-1111**: A write MUST succeed when its invalidation cannot reach the cache. After such a failure, no answer kept before that write MAY be served by the copy that saw the failure, and no other copy MAY serve it for longer than `Cache:EpochCheckSeconds` (default 2 seconds). This MUST hold without an operator action and without a restart. One case is outside this guarantee: if a service process stops between committing a write and invalidating, the older answers can be served until their time to live (FR-1104). This case is recorded as a known gap.
- **FR-1112**: A read that was started before a write and ends after it MUST NOT leave its older answer in the cache as the current answer.
- **FR-1113**: An answer from the cache that cannot be read, or that was written by a different version of the answer's shape, MUST be ignored, replaced from the database and counted as a fallback.
- **FR-1114**: The cache MUST be off unless it is switched on in settings. When it is off (the default when the setting is not given), or no cache is configured, the service MUST start and behave exactly as before this feature, without requiring any cache connection details.

**Operation and quality**

- **FR-1115**: The cache MUST sit behind one interface in the application layer, with the cache technology in the infrastructure layer only, so the technology can be replaced and a test can use a fake. Existing services keep their behaviour and tests; the cached reads are added without changing their callers.
- **FR-1116**: The service MUST count, per kind of item, hits, misses, fallbacks (with the reason) and invalidations, and make the counts available as metrics with the service's other metrics. Metric labels MUST NOT hold organizer identifiers, user identifiers, item IDs or cached content.
- **FR-1117**: Cache failures MUST be logged as warnings with the reason and the correlation identifier where there is one, rate-limited so an outage does not flood the log. Logs MUST NOT include cached content or the connection secret.
- **FR-1118**: The service MUST read the following from settings, check them at start and stop with a message naming the setting when one is wrong: whether the cache is on, the connection details (a secret, handled like the other secrets), the time to live and the waiting limit. The cache switch defaults to off; the connection details are required, and checked, only when the switch is on. The other settings have defaults that suit local development, and `.env.example` and the local Compose setup turn the cache on.
- **FR-1119**: The local Docker Compose setup MUST start the cache next to the database, with a setting in `.env.example`, and the README MUST describe the settings, switching the cache off, and how to check the cache works.
- **FR-1120**: Automated tests MUST cover, for each kind of item: a hit after a miss, invalidation by create, update and delete, tenant separation of keys, the permission check before the cache, behaviour with the cache stopped, recovery after the cache returns, and a failed invalidation followed by recovery. The existing test suites MUST pass with the cache on and with the cache off.
- **FR-1121**: `docs/compliance-report.md` MUST list `INT-04` with its result, implementing files and covering tests; `docs/integrations.md`, `docs/architecture.md` and the README MUST describe the cache as built and no longer as a proposal; an ADR MUST record the choices of what is cached, how invalidation works and how recovery is guaranteed.

### Key Entities

- **Cached answer**: the content of one cached read, kept under a key for a limited time. Attributes: organizer, kind of item, the item or list it answers, the shape version of the answer, the time it expires. It is never the source of truth and can be dropped at any time.
- **Cache key**: the identity of a cached answer. Begins with the organizer's identifier, then module, kind of item and ID or request form.
- **Invalidation**: the act of making kept answers unusable because a write changed what they show. Every kind of write has a list of the kept answers it reaches (FR-1106).
- **Cache setting**: the on/off switch, connection details, time to live and waiting limit, read at start.
- **Cache metric**: a count of hits, misses, fallbacks and invalidations per kind of item.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-1101**: Two parts, both checked.
  - **(a) Database reads, asserted.** With the cache warm, repeated reads of the same event, venue, event list and venue list cause at most one database read per time to live. For a ticket type and its list, the same holds apart from the live-figures query (FR-1107). This is checked by counting database statements, not by timing.
  - **(b) Latency, asserted as a floor.** In the local performance test, with the same data and load, the 95th percentile of a read of one event, one venue, the event list and the venue list is at least 10 % lower with the cache warm than without it, both for 2 000 sequential reads and for 20 concurrent clients. Ticket type reads are measured and reported, not asserted, because the live figures are still read from the database.
- **SC-1102**: In tests that update, create and delete each kind of item, 100 % of reads after an acknowledged write (from the same and from a second copy of the service) show the new state; 0 reads show data older than the write.
- **SC-1103**: In tests with two organizers using the same IDs and filters, 0 answers are ever given across organizers, for every cached read.
- **SC-1104**: With the cache stopped for the whole run, the full existing test suite passes unchanged, and every cached read and every write returns the same status code and body as with the cache on; no request is slower than the waiting limit plus the database time, apart from the requests that arrive before the circuit breaker opens (at most `Cache:Breaker:FailuresBeforeOpen` consecutive failed cache calls).
- **SC-1105**: After the cache returns from an outage in which an item was written, 0 reads on the copy that saw the outage, and 0 reads on any other copy after `Cache:EpochCheckSeconds` plus one second, show the item's content from before the outage.
- **SC-1106**: A burst of 100 simultaneous reads of one unkept answer causes no more than 2 database reads (1 in the normal case), not 100.
- **SC-1107**: A ticket type read after an order is placed, paid, cancelled, refunded or expired shows the correct tickets sold, held and available at once in 100 % of test runs, with the cache on.
- **SC-1108**: A person new to the project can start the cache with the database from the README and see a hit counted in the metrics in under 10 minutes.
- **SC-1109**: `INT-04`'s verify step ("update invalidates the cached value") passes and is recorded in the compliance report with its tests; coverage of the domain and application code stays at or above the project gate of 80 % lines.

## Assumptions

- **Scope is the six reads of FR-1101.** The decision in `configuration.md` (`B04`: in-memory + Redis) says "cache public event listings and ticket availability". This feature caches venue, ticket type and event reads as the owner asked. Ticket availability is not served from the cache (FR-1107) because it changes with time and orders; caching it, and the other candidates named in `docs/integrations.md` (organizer directory, idempotency store, job lease store, ticket counts, attendance summary, rate limiter), are separate decisions and out of scope.
- **Correctness comes before hit rate.** An answer is never served if it may be older than a write. When that cannot be shown (for example after a failed invalidation), the answer is dropped and read again from the database. This is a stricter rule than "stale for at most the time to live" and is chosen because prices and sale status are money-relevant; `/speckit-clarify` may revisit it.
- **Shared store, many copies.** The cache is shared by all copies of the service. The `B04` answer also names an in-memory layer; the plan may use one only if it keeps FR-1106 and FR-1111 true across copies (for example with a very short time to live or with invalidation reaching every copy).
- **No endpoint or contract change.** The OpenAPI document, response bodies, status codes, headers and error types do not change. No cache control headers for callers are added by this feature.
- **Time to live and waiting limit defaults**: 5 minutes and 200 milliseconds, from the checklist example and common practice; both are settings, not values per organizer.
- **Per-organizer data only.** Venues, ticket types and events belong to one organizer and have no per-user variations, so answers are kept per organizer, not per user; the permission check (FR-1103) is what decides who may see them.
- **Soft deletes and versions.** Deleted items are never served (FR-1106). The version number in every answer stays the current one, so optimistic concurrency (`API07`) keeps working.
- **The 40 % latency figure is a goal, not a local assertion.** It applies to an environment where the database is on another host or holds a realistic data volume. It is not asserted locally (see SC-1101). A run against such an environment is a follow-up and is not required to close feature 011.
- **Operations run on their own scale.** Cache size, eviction policy, persistence and high availability of the cache in a deployed environment belong to the deployment (`OPS-01` to `OPS-03`, Phase 3); this feature requires only that the service is safe whatever the cache does.
- **Secrets.** The connection details join the secrets documented in `docs/operations/secrets.md` (`SEC-04`), and the startup check treats them like the others.
- **Checklist items exercised**: `INT-04` (promoted to Phase 1 on 2026-12-05), `SEC-06` (tenant isolation of keys), `SEC-04` (secret settings), `OBS-04` (metrics), `OBS-02` (logs without sensitive data), `CB-02` and `CB-03` (interface in the application layer, one composition method per layer), `TST-04`, `TST-05`, `OPS-04` (compliance report).
- **Out of scope**: caching of orders, tickets, check-ins and attendance; a shared rate limiter; a cache for idempotency keys or job leases; a message queue (feature 012); real-time push of changes (`INT-07`, feature 012); public caching headers or a content delivery network; warming the cache at start; a screen or endpoint to clear the cache by hand.
