# Feature Specification: Foundation + Events CRUD

**Feature Branch**: `001-foundation-events-crud`

**Created**: 2026-11-29

**Status**: Draft

**Input**: User description: "Foundation + Events CRUD. Set up the solution foundation (layered structure, single composition root per layer, health checks, structured logging, central error handling, standard success envelope, versioned kebab-case API routes, local dev environment with containers) and deliver the sample Events resource with full create, read, update, delete and paged list. Events belong to an organizer, are soft-deleted, carry audit columns, and use optimistic concurrency on update. Venues, ticket types, orders, tickets and check-ins are out of scope (later features); multi-tenancy and auth arrive in feature 002, but the design must allow tenant scoping to be added without rework."

## Clarifications

### Session 2026-11-29

- Q: When a client resends exactly the same update with the version it used the first time (e.g. a retry after a timeout when the first attempt succeeded), what should the second request get back? → A: A stale version always gets "conflict", even if the submitted values match what is stored; the client re-fetches to see the current state.
- Q: When an organizer sends a start or end time with a time-zone offset, should the service return it as the same moment in UTC or keep the offset that was sent? → A: Accept any offset, store the moment, and always return it in UTC; "same" means the same moment in time.
- Q: Must an organizer supply the version they last read when deleting an event? → A: No; delete needs no version and always applies to the current event; a deleted or missing event gets "not found".
- Q: Can one organizer have two active events with the same title, or must titles be unique within an organizer? → A: No uniqueness rule; titles may repeat, and events are told apart by identifier.
- Q: What default maximum request body size and request timeout should the service ship with (both configurable)? → A: 1 MB body, 30-second timeout.

## User Scenarios & Testing *(mandatory)*

Actors in this feature:

- **Organizer**: the business that runs events and, from feature 002, is the tenant. In this feature there is no sign-in, so every request acts on behalf of one configured default organizer.
- **Developer**: builds and runs the service locally.
- **Operator**: watches the running service, checks its health and investigates failures.

### User Story 1 - Run the service locally and confirm it is healthy (Priority: P1)

A developer clones the repository, starts the local dependencies with one command, runs the service with the documented steps, and confirms the service is alive and ready to handle requests.

**Why this priority**: Every other story, and every later feature, depends on a service that starts reliably and reports its own health. Without it nothing else can be built or verified.

**Independent Test**: From a fresh clone on a machine with the documented prerequisites, follow the README, start dependencies and the service, then call the liveness and readiness checks.

**Acceptance Scenarios**:

1. **Given** a fresh clone and the documented prerequisites, **When** the developer runs the single documented command to start local dependencies, **Then** only the dependencies this feature needs (the database) start, and they become usable without manual steps.
2. **Given** the service is running and the database is reachable, **When** the liveness check is called, **Then** it reports alive; **When** the readiness check is called, **Then** it reports ready.
3. **Given** the service is running and the database is stopped, **When** the readiness check is called, **Then** it reports not ready, while the liveness check still reports alive.
4. **Given** a required setting is missing or invalid, **When** the service starts, **Then** it refuses to start and names the setting that is wrong.
5. **Given** the service is running in development, **When** the developer opens the API documentation page, **Then** it lists every version-1 endpoint with its inputs, success responses and error responses, and lets the developer pick the API version.
6. **Given** a change is pushed, **When** the automated pipeline runs, **Then** it builds, checks formatting, runs all tests, publishes coverage, scans dependencies and secrets, and only after all of that passes builds the service's container image.

---

### User Story 2 - Create an event and view it (Priority: P1)

An organizer creates an event by giving it a title, an optional description, and a start and end time. The organizer can then open that event by its identifier and see exactly what was saved, along with when it was created and by whom.

**Why this priority**: Creating and viewing events is the core of the reference resource. It exercises every layer (input validation, business rules, storage, response format) and sets the pattern that every later resource will follow.

**Independent Test**: Create an event with valid data, then fetch it by the returned identifier and compare the fields.

**Acceptance Scenarios**:

1. **Given** valid event details, **When** the organizer creates an event, **Then** the event is saved, the response confirms creation, includes the new event wrapped in the standard success format, and states where the event can be fetched.
2. **Given** an event was created, **When** the organizer fetches it by identifier, **Then** the response contains the same title, description, start and end (start and end as the same moments in time, expressed in UTC), plus its identifier, its version, creation time and creator, and its owning organizer is the default organizer.
3. **Given** event details with a missing title, or an end before the start, **When** the organizer tries to create the event, **Then** nothing is saved and the response is a validation error that names each invalid field.
4. **Given** an identifier that does not belong to any event, **When** the organizer fetches it, **Then** the response is a standard "not found" error.

---

### User Story 3 - Browse events as a paged list (Priority: P2)

An organizer browses their events one page at a time, optionally narrowed by title text and by a start-date range, and sorted by a chosen field.

**Why this priority**: Organizers need to find events once they have more than a handful. It also sets the paging, filtering and sorting pattern for all later collections.

**Independent Test**: Create 25 events, request the first page with default settings, then the second page, then a filtered and sorted page, and check the counts, order and paging information.

**Acceptance Scenarios**:

1. **Given** 25 events exist, **When** the organizer requests the list without paging options, **Then** the response contains the first 20 events and paging information showing page 1, page size 20, total count 25 and total pages 2.
2. **Given** 25 events exist, **When** the organizer requests page 2, **Then** the response contains the remaining 5 events, with no event repeated from page 1.
3. **Given** events with different titles and start times, **When** the organizer filters by title text and a start-date range and sorts by start time, **Then** only matching events are returned, in the requested order, with ties broken consistently so repeated requests return the same order.
4. **Given** a request that sorts or filters by a field that is not allowed, or asks for more than 100 events per page, **When** the organizer requests the list, **Then** the response is a validation error that names the problem.
5. **Given** no events match, **When** the organizer requests the list, **Then** the response is an empty list with paging information showing a total count of 0, not an error.

---

### User Story 4 - Update an event without overwriting someone else's change (Priority: P2)

An organizer changes an event's details. If someone else changed the same event after the organizer last loaded it, the update is refused, so neither person silently loses work.

**Why this priority**: Correcting event details is routine. Protecting against lost updates is required by the project rules and sets the pattern for later resources where concurrent changes matter more (seats, orders).

**Independent Test**: Load an event, update it with the version that was loaded, then try a second update with the same, now outdated, version.

**Acceptance Scenarios**:

1. **Given** an event and its current version, **When** the organizer submits valid changes with that version, **Then** the changes are saved, the response returns the updated event with a new version, and the last-updated time and updater are recorded.
2. **Given** an event that was changed after the organizer loaded it, **When** the organizer submits changes with the old version, **Then** nothing is saved and the response is a standard "conflict" error saying the event was changed by someone else.
3. **Given** two updates sent at the same time with the same version, **When** both are processed, **Then** exactly one succeeds and the other receives the "conflict" error.
4. **Given** invalid changes (for example an end before the start), **When** the organizer submits them, **Then** nothing is saved and the response is a validation error.
5. **Given** an event that does not exist or was deleted, **When** the organizer tries to update it, **Then** the response is a standard "not found" error.

---

### User Story 5 - Remove an event (Priority: P3)

An organizer removes an event they no longer want. The event disappears from every view, but its record is kept so it can be traced later.

**Why this priority**: Needed to complete the full set of create, read, update and delete operations, but organizers do it less often than the other actions.

**Independent Test**: Create an event, delete it, then try to fetch it, list it and update it.

**Acceptance Scenarios**:

1. **Given** an existing event, **When** the organizer deletes it, **Then** the response confirms success with no content, and the event's record is kept and marked as deleted, with the time and the actor of the deletion.
2. **Given** a deleted event, **When** the organizer fetches it by identifier, **Then** the response is a standard "not found" error; **When** the organizer lists events, **Then** it does not appear and is not counted.
3. **Given** a deleted or non-existent event, **When** the organizer deletes it again, **Then** the response is a standard "not found" error and nothing changes.

---

### User Story 6 - Trace a request and get consistent errors (Priority: P2)

An operator investigating a problem takes the correlation identifier from a response (or from a caller's report) and finds every log entry for that request. Every caller, whatever went wrong, receives errors in one predictable format that never exposes internal details.

**Why this priority**: Consistent errors and traceable logs are what make every later feature supportable. They must be in place before more endpoints are added.

**Independent Test**: Send requests that succeed, fail validation, hit an unknown address, use an unsupported method, and trigger an unexpected failure; check each response's format and correlation identifier, then search the logs by that identifier.

**Acceptance Scenarios**:

1. **Given** a request that carries a correlation identifier, **When** it is processed, **Then** the response returns the same identifier and every log entry written for that request includes it.
2. **Given** a request without a correlation identifier, **When** it is processed, **Then** the service generates one, returns it in the response and uses it in the logs.
3. **Given** any failing request (validation error, unknown address, unsupported method, unsupported content type, conflict, not found or unexpected failure), **When** the response is returned, **Then** it uses the one standard error format, includes the correlation and trace identifiers, and the error is logged exactly once.
4. **Given** an unexpected failure outside the development environment, **When** the error response is returned, **Then** it contains no stack traces, database statements or internal messages.
5. **Given** the service runs outside the development environment, **When** it writes logs, **Then** each entry is structured and includes timestamp, level, message, correlation identifier, trace identifier, user identifier, environment and version, and no passwords, tokens or personal data in clear text.
6. **Given** trace export is configured, **When** an operator looks up one event request, **Then** a single trace shows the incoming request and the database calls it made.
7. **Given** any response, **When** it is returned, **Then** it carries the standard security headers, and responses containing organizer data are marked as not cacheable.

---

### Edge Cases

- A title that is empty or only whitespace is rejected; surrounding whitespace is trimmed before saving.
- A title longer than 200 characters or a description longer than 4,000 characters is rejected with a validation error.
- An end time equal to the start time is rejected; an end must be strictly after the start.
- A start or end time sent with a non-UTC offset (for example `+07:00`) is accepted and returned as the same moment in UTC; a time sent with no offset at all is rejected, because its moment is ambiguous.
- A new event whose start time is in the past is rejected. An update may keep an existing start time that is now in the past, but may not move the start to a different past time.
- Client-supplied values for the identifier, organizer, version on create, audit fields or deletion flag are ignored; the service always sets them itself.
- An update without a version is rejected with a validation error rather than treated as "overwrite whatever is there".
- A resent update (for example a client retry after the first attempt already succeeded) carries a stale version and is answered with "conflict", even when its values match what is stored; nothing changes.
- An identifier that is not in a valid format is treated as "not found".
- A page number below 1 or a page size below 1 or above 100 is rejected; a page number beyond the last page returns an empty list with correct paging information.
- A request body that is malformed or empty when one is required is rejected with the standard error format. A body larger than the configured maximum (default 1 MB) is rejected as "too large", also in the standard error format.
- A request that runs longer than the configured timeout (default 30 seconds) is stopped and returns the standard error format.
- A plain (unencrypted) request outside development is redirected to the secure address.
- If the database becomes unavailable while the service runs, requests fail with the standard error format (no internal details), readiness reports not ready, and the service recovers without a restart once the database returns.
- A request to any address that does not exist under the versioned path returns the standard "not found" error, not an empty or default page.

## Requirements *(mandatory)*

### Functional Requirements

**Foundation**

- **FR-001**: The system MUST be organized into separate layers (domain, application, infrastructure, API) whose dependencies point only inward, and this rule MUST be checked automatically so a violation fails the build.
- **FR-002**: Each layer MUST expose exactly one registration entry point, and the service's startup MUST do nothing except call those entry points.
- **FR-003**: Developers MUST be able to start all local dependencies this feature needs with one documented command, and to build, run and test the service from a fresh clone using only the README.
- **FR-004**: The system MUST load its settings into typed, validated settings at startup and MUST refuse to start, naming the faulty setting, when a required value is missing or invalid.
- **FR-005**: Secrets MUST NOT be stored in source-controlled files; local secrets come from a git-ignored source with a documented example file.
- **FR-006**: The system MUST provide a liveness check (process only) and a readiness check (including the database). Detailed check output MUST be shown only to internal callers.
- **FR-007**: The system MUST write structured logs (named fields, not text built by string concatenation). Outside development, logs MUST be machine-readable and include timestamp, level, message, correlation identifier, trace identifier, user identifier, environment and version, with framework noise reduced to warnings.
- **FR-008**: The system MUST accept a caller's correlation identifier or generate one, return it in every response, include it in every log entry for that request, and forward it on any outbound call.
- **FR-009**: Passwords, tokens, authorization values and personal data fields MUST be masked in logs, and request and response bodies MUST NOT be logged by default.
- **FR-010**: Every successful response that has a body MUST use one standard envelope with the result under `data` and supporting information (such as paging) under `meta`. Responses with no content and health checks are exempt. The envelope MUST be applied in one shared place, not built by each endpoint.
- **FR-011**: Every error response MUST use one standard problem format (status, title, detail, field errors where relevant, trace identifier and correlation identifier). This covers validation errors, not found (including unknown addresses), method not allowed, unsupported content type, request too large, conflict and unexpected failures, including errors raised before a request reaches an endpoint.
- **FR-012**: One central error handler MUST translate failures into the standard error format, log each failure exactly once with its correlation identifier, and hide stack traces, database statements and internal messages outside development.
- **FR-013**: All endpoints MUST be addressed under a version-1 path prefix, using lowercase, hyphenated, plural resource names (events are addressed as `/api/v1/events`).
- **FR-014**: The service MUST follow standard web semantics: creation returns "created" with the new resource's location; deletion returns "no content"; reads change nothing; repeating an update or delete has no further effect on stored data (a repeated update carries a now-stale version and is answered "conflict"; a repeated delete is answered "not found"); an unsupported method returns "method not allowed" listing the allowed methods.
- **FR-015**: Every request body MUST be validated before any business logic runs, returning a validation error that lists each invalid field. Business rules (such as end after start) MUST also be enforced by the event itself, so they hold no matter how the event is changed.
- **FR-016**: The data model and its constraints (identifiers, required fields, maximum lengths, indexes) MUST be created and changed only through versioned schema changes kept in source control. Schema changes MUST NOT be applied automatically at startup in production.
- **FR-017**: Development sample data MUST be loadable repeatedly without creating duplicates, and only in development and test environments.
- **FR-018**: The system MUST publish a machine-readable API description for each API version, including error responses and a placeholder for the security scheme that feature 002 fills in, and a browsable documentation page with a version selector. The page MUST be off in production unless explicitly enabled.
- **FR-019**: Outside development, the system MUST redirect plain requests to the secure address and tell browsers to use only secure connections. On every response it MUST stop browsers from guessing content types, and it MUST mark responses containing organizer data as not cacheable. It MUST enforce a configured maximum request body size (default 1 MB) and a configured request timeout (default 30 seconds); later endpoints may override these limits individually.

**Tracing, automated pipeline and delivery**

- **FR-050**: The system MUST record traces for incoming requests, outgoing calls and database calls, and MUST export them to a destination set in configuration. Export MUST be off unless configured.
- **FR-051**: An automated pipeline MUST run on every push and pull request. It MUST build with zero warnings, check formatting, run unit, integration and architecture tests, collect and publish coverage, and scan dependencies and source for known vulnerabilities and leaked secrets. Any failure, including a High or Critical finding, MUST fail the pipeline.
- **FR-052**: The pipeline MUST build the service's container image only after build and tests pass. The image MUST use a minimal pinned base, run as a non-root user, contain no secrets, exclude unneeded files, and be tagged with the commit identifier.

**Events**

- **FR-020**: Organizers MUST be able to create an event with a title (required, 1–200 characters after trimming), a description (optional, up to 4,000 characters), a start time and an end time (both required, each with an explicit offset or in UTC; end strictly after start; start not in the past at creation). Times are stored as moments in time and always returned in UTC; the offset the organizer sent is not kept. A time without any offset is rejected with a validation error.
- **FR-021**: The system MUST assign each event a time-ordered unique identifier, and MUST record created time and creator, and last-updated time and updater, automatically on every save.
- **FR-022**: Each event MUST belong to exactly one organizer. The owning organizer MUST be taken from the server-side request context, never from the request body, address or headers. In this feature that context always resolves to one configured default organizer.
- **FR-023**: Every read, list, update and delete of events MUST be restricted to the current organizer automatically, in one central place, so that individual operations cannot forget the restriction. An event belonging to a different organizer MUST behave as "not found".
- **FR-024**: Organizers MUST be able to fetch one event by its identifier, receiving its identifier, title, description, start, end, version, and created and updated time and actor.
- **FR-025**: Organizers MUST be able to list events page by page: default page size 20, maximum 100, page numbers starting at 1, with paging information (page, page size, total count, total pages) in `meta`.
- **FR-026**: The event list MUST support filtering by title text (case-insensitive contains) and by a start-time range, and sorting by title, start time or created time, ascending or descending. The default order is start time ascending. Every order MUST break ties by identifier so the order is stable. Any filter or sort field not on this allow-list MUST be rejected with a validation error.
- **FR-027**: Organizers MUST be able to update an event's title, description, start and end by supplying the version they last read. If that version is no longer current, the update MUST be refused with a "conflict" error and nothing saved. A successful update MUST return the event with its new version.
- **FR-028**: Deleting an event MUST mark it as deleted (with deletion time and actor) instead of erasing it. A delete does not take a version and is not checked for concurrent changes; it always applies to the event's current state. Deleted events MUST be excluded automatically from every read, list, count and update.
- **FR-029**: Events MUST NOT be exposed in the internal storage shape; responses use a dedicated outward-facing shape.
- **FR-030**: When a data constraint is violated (for example a duplicate where uniqueness is required), the system MUST return a "conflict" error rather than an unexpected failure. Events have no uniqueness rule other than their identifier: an organizer may have several events with the same title, even at the same start time.

**Readiness for later features**

- **FR-040**: Adding authenticated organizers (tenants) in feature 002 MUST require only replacing how the current organizer and current user are resolved, not changing event business logic, event endpoints or existing stored data beyond attaching the existing default organizer.
- **FR-041**: Events MUST be the reference pattern for later resources: create, fetch, list, update and delete pass through every layer and are covered by tests.

### Key Entities

- **Event**: Something an organizer runs and will later sell tickets for. Attributes: identifier, owning organizer, title, description, start time, end time, version (changes on every save), created time and actor, last-updated time and actor, deleted flag with deletion time and actor. Later features attach venues and ticket types to it.
- **Organizer**: The business that owns events; becomes the tenant in feature 002. In this feature it is referenced only by identifier, and a single default organizer is configured; no organizer management exists yet.
- **Actor**: Who performed a change, recorded on create, update and delete. In this feature, without sign-in, it is a fixed system actor; from feature 002 it is the signed-in user.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: A developer new to the project gets from a fresh clone to a running service that reports ready in under 15 minutes, using only the README and one command to start dependencies.
- **SC-002**: 100% of successful responses with a body use the standard success envelope, and 100% of error responses use the standard error format with correlation and trace identifiers, as verified by automated tests covering every endpoint and every error type in FR-011.
- **SC-003**: In repeated tests of two simultaneous updates to the same event version, exactly one update succeeds and the other is refused as a conflict, in 100% of runs.
- **SC-004**: Deleted events appear in 0 fetch, list or count results, and their records remain retrievable from storage for tracing.
- **SC-005**: With 10,000 events stored, 95% of list and single-event requests complete in under 1 second on a developer machine.
- **SC-006**: For any request, an operator can find every log entry it produced by searching for its correlation identifier, with no entries missing the identifier.
- **SC-007**: Readiness reports "not ready" within 10 seconds of the database becoming unreachable and "ready" again within 10 seconds of it returning, without restarting the service.
- **SC-008**: Automated checks fail the build in 100% of cases where an inner layer is made to depend on an outer layer.
- **SC-009**: Automated tests for this feature cover every acceptance scenario above, and at least 80% of the lines in the domain and application layers.
- **SC-010**: The pipeline fails in 100% of cases where a change introduces a dependency with a known High or Critical vulnerability, a leaked secret, a formatting error, a build warning or a failing test, and in those cases no container image is produced.
- **SC-011**: The documentation page lists 100% of the version-1 endpoints this feature delivers.

## Assumptions

- **No sign-in in this feature.** Every request acts as one configured default organizer and a fixed system actor. Authentication, authorization, real tenants and the audit trail of actions (as distinct from the audit columns on each event) arrive in feature 002.
- **Event fields are kept minimal**: title, description, start, end. Publication status, time-zone display, venue, capacity and pricing are deferred to the features that need them (venues and ticket types in 003, a public event feed later).
- **Offset paging only.** The organizer's event list uses page number and page size. The cursor-paged public event feed named in the project rules is not part of this feature.
- **Start time in the past** is rejected on create, because organizers create events to sell tickets for them. Importing historical events is not supported.
- **Update replaces all editable fields** (title, description, start, end) in one request; partial updates are not offered in this feature.
- **Deleting is final for organizers** in this feature: there is no undelete or "view deleted events" option.
- **Local dependencies** for this feature are only the database. Queue, cache, object storage, notifications and real-time messaging are Phase 2 and are not started locally yet.
- **Added to this feature beyond the original description**: the API documentation page (`API-03`), secure transport, security headers and request limits (`API-13`), trace export (`OBS-05`), the automated pipeline (`CB-06`, `SEC-08`, `TST-02`) and the service container image (`DEL-02`). They are foundation work with no dependency on sign-in, and the quality checks must be enforced from the first feature onward.
- **Moved to feature 002**: rate limiting (`API-11`) and cross-origin rules (`API-12`). Rate limits are per user or client, and the cross-origin rules are about credentials, so both need the sign-in that 002 adds.
- **No-store marking** applies in this feature to every response containing organizer data. Feature 002 narrows it to authenticated responses if needed.
- **Out of scope**: venues, ticket types, orders, tickets, check-ins, background workers, external integrations and idempotency keys (features 003–006).
