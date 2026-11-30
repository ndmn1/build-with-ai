# Feature Specification: Multi-Tenancy, Authentication, Authorization and Audit Trail

**Feature Branch**: `002-tenancy-auth-audit`

**Created**: 2026-12-01

**Status**: Draft

**Input**: User description: "Feature 002: multi-tenancy, authentication and authorization, and an append-only audit trail, plus rate limiting and CORS"

## Clarifications

### Session 2026-12-01

- Q: Which roles and permissions does this feature define? → A: Organizer administrator (view events, manage events, view audit trail), Event manager (view events, manage events), Door staff (view events only; check-in permissions follow in feature 006).
- Q: Which attempts does the audit trail record? → A: Successful changes only; refused attempts (no permission, conflicts, validation) appear only in the logs.
- Q: Can organizer users view the audit trail in this feature? → A: Yes: organizer administrators can list their own organizer's audit records page by page, filtered by item, user, action and time.
- Q: Should the service keep its own list of known organizers and refuse credentials whose organizer is unknown or suspended? → A: Yes: the service keeps an organizer list (identifier, name, active/suspended status), set up by scripts or schema changes with no management operations in this feature; an unknown or suspended organizer gets "forbidden".
- Q: Besides the user's identifier, should each audit record store the user's display name? → A: Yes: the identifier plus the display name from the credential at the time of the action (identifier only if the credential carries no name); no email address.
- Q: Which rate limit does a request with a rejected credential (expired, forged, wrong audience) count against? → A: The sender's network address, under the anonymous limit, exactly like a request with no credential.

## User Scenarios & Testing *(mandatory)*

Actors in this feature:

- **Organizer (tenant)**: the business that runs events. Each organizer's data is completely separate from every other organizer's data.
- **Organizer user**: a person who works for one organizer and signs in through the organizer's identity provider. What they may do depends on their role (see FR-110).
- **Identity provider**: the external sign-in service that verifies who a user is and issues the signed credential the service accepts. The service does not store passwords.
- **Browser client**: a web page on another site (for example a future organizer portal) that calls the service from a user's browser.
- **Developer / operator**: builds, runs and supports the service, as in feature 001.

### User Story 1 - Only signed-in users can use the service (Priority: P1)

An organizer user signs in with the identity provider and calls the service with the credential it issued. Calls without a credential, or with an expired, forged or wrongly addressed credential, are refused. Changes the user makes are recorded as made by that user, not by a system placeholder.

**Why this priority**: Every other story in this feature, and every later feature, depends on knowing who is calling. Until this exists, anyone who can reach the service can read and change any data.

**Independent Test**: Call every event operation with no credential, with an expired credential, with a credential meant for another service, with a tampered credential, and with a valid credential; then create an event with the valid credential and check who is recorded as its creator.

**Acceptance Scenarios**:

1. **Given** a request with no credential, **When** it calls any event operation, **Then** the response is the standard "not authenticated" error and nothing is read or changed.
2. **Given** a credential that is expired, has an invalid signature, was issued by an untrusted issuer, or is meant for a different service, **When** it is used, **Then** the response is the standard "not authenticated" error.
3. **Given** a valid credential, **When** the user creates or updates an event, **Then** the event records that user (by their identity-provider identifier) as creator or updater.
4. **Given** the service is running, **When** anyone calls the liveness check, the readiness check or (where enabled) the API documentation page, **Then** these work without a credential, because they are explicitly marked public.
5. **Given** the API documentation page is open in development, **When** the developer views an event operation, **Then** it shows that a credential is required and lets the developer supply one to try the operation.
6. **Given** a developer on a local machine with no external identity provider, **When** they follow the README, **Then** they can obtain valid test credentials for a chosen user, organizer and role.

---

### User Story 2 - Each organizer sees and changes only its own data (Priority: P1)

Two organizers use the service at the same time. Each one's users see, list, change and delete only their own organizer's events. An attempt to reach another organizer's event behaves exactly as if that event did not exist. Which organizer a user belongs to is decided only by the signed credential, never by anything else the caller sends.

**Why this priority**: Leaking one organizer's events, orders or attendee data to another is the most serious failure this product can have. It must be in place before any more organizer data (venues, orders, attendees) is added.

**Independent Test**: Sign in as a user of organizer A and a user of organizer B, have each create events, then have each try to fetch, list, update and delete the other's events, including by sending the other organizer's identifier in headers, query text and body fields.

**Acceptance Scenarios**:

1. **Given** organizers A and B each have events, **When** a user of A lists events, **Then** only A's events are returned and the total count includes only A's events.
2. **Given** an event belonging to B, **When** a user of A fetches, updates or deletes it by identifier, **Then** the response is the standard "not found" error and B's event is unchanged.
3. **Given** a user of A, **When** they create an event while sending B's organizer identifier in a header, query text or body field, **Then** the event belongs to A, and the extra value is ignored.
4. **Given** a valid credential that names no organizer, an organizer the service does not know, or a suspended organizer, **When** it is used for any organizer operation, **Then** the response is the standard "forbidden" error and nothing is read or changed.
5. **Given** organizer A is suspended and later reactivated, **When** A's users call the service while A is suspended, **Then** they get "forbidden"; **When** A is reactivated, **Then** their requests succeed again and all of A's data is unchanged.
6. **Given** the events created during feature 001 for the configured default organizer, **When** this feature is deployed, **Then** that organizer is on the organizer list as an active, named organizer, and its events remain visible to its users, with no data lost.

---

### User Story 3 - Users can only do what their role allows (Priority: P2)

An organizer gives each of its users a role. A user who may only view events can list and open them but cannot create, change or delete them. A user who manages events can do all of these. Refused actions change nothing and say clearly that the user is not allowed.

**Why this priority**: Organizers have staff with different responsibilities (for example door staff who should not edit events or, later, prices). Without roles every signed-in user can do everything.

**Independent Test**: For each role, call every event operation and compare the outcome with the role table in FR-110.

**Acceptance Scenarios**:

1. **Given** a user whose role allows viewing but not managing events, **When** they create, update or delete an event, **Then** the response is the standard "forbidden" error and nothing changes.
2. **Given** the same user, **When** they list or fetch events of their own organizer, **Then** the requests succeed.
3. **Given** a user whose role allows managing events, **When** they create, update and delete an event of their own organizer, **Then** each request succeeds.
4. **Given** a user with no recognised role, **When** they call any organizer operation, **Then** the response is the standard "forbidden" error.
5. **Given** a user who is not allowed an action and targets another organizer's event, **When** they call it, **Then** the response does not reveal whether that event exists (the user gets either "forbidden" for lacking the permission or "not found", never a response that differs depending on whether the other organizer's event exists).
6. **Given** every protected operation, **When** the automated tests run, **Then** each one is checked for "not authenticated" without a credential, "forbidden" without the needed permission, and "not found" for another organizer's resource.

---

### User Story 4 - Every important change leaves a permanent record (Priority: P2)

When an organizer user creates, changes or deletes an event, the service writes a record of who did what, to which item, when, with what result, and with which correlation identifier. The record is saved together with the change: if the change is saved, so is its record, and if the change fails, no "succeeded" record is left behind. Records can be added but never changed or removed through the service.

**Why this priority**: Organizers handle money and attendee personal data. They and Acme must be able to answer "who changed this, and when?" This feature sets up the trail so that later features (price changes, refunds, user management) only add new entries to it.

An organizer administrator can look through their own organizer's records, narrowed by item, user, action and time, to answer that question without asking Acme.

**Independent Test**: Create, update and delete an event as a known user and check that each change produced exactly one matching record; force a change to fail after its record was prepared and check that neither the change nor a record was saved; check that no operation exists to edit or delete records; list the records as an organizer administrator of each of two organizers.

**Acceptance Scenarios**:

1. **Given** a user of organizer A, **When** they create an event, **Then** one audit record exists with that user's identifier and display name, the action "event created", the item type "event", the event's identifier, the time, the outcome "succeeded", the request's correlation identifier, and organizer A.
2. **Given** an existing event, **When** a user updates it, **Then** an audit record "event updated" exists and shows which fields changed, with their old and new values.
3. **Given** an existing event, **When** a user deletes it, **Then** an audit record "event deleted" exists.
4. **Given** a change that fails after its audit record was prepared (for example a version conflict or a storage failure), **When** the request ends, **Then** neither the change nor its audit record is saved.
5. **Given** an attempt refused before anything changes (not authenticated, forbidden, not found, validation error, conflict or rate limited), **When** the request ends, **Then** no audit record is written; the refusal appears only in the logs.
6. **Given** any audit record, **When** anyone tries to change or delete it through the service, **Then** no such operation exists, and direct attempts to change stored records are refused by the storage rules.
7. **Given** organizers A and B each have audit records, **When** an organizer administrator of A lists audit records, **Then** only A's records are returned, newest first, page by page, with paging information.
8. **Given** an organizer administrator, **When** they filter the list by item type and item identifier, by actor, by action or by a time range, **Then** only matching records are returned; a filter on any other field is rejected with a validation error.
9. **Given** an event manager or door staff user, **When** they list audit records, **Then** the response is the standard "forbidden" error.

---

### User Story 5 - The service protects itself from overuse (Priority: P3)

A single user, client or anonymous address that sends too many requests in a short time is slowed down with a clear "too many requests" answer that says when to try again. Other users are not affected.

**Why this priority**: On-sale peaks and misbehaving scripts must not take the service down for every organizer. It matters most once ticket sales arrive (feature 004), but the rule is cheapest to set up together with sign-in, because limits are counted per user.

**Independent Test**: Send more requests than the configured limit as one user and check that the excess is refused with a retry time while a second user's requests still succeed; repeat for anonymous requests from one address.

**Acceptance Scenarios**:

1. **Given** a configured limit, **When** one signed-in user exceeds it within the limit window, **Then** further requests get the standard "too many requests" error with an indication of how many seconds to wait, until the window resets.
2. **Given** user X has been limited, **When** user Y (of the same or another organizer) sends requests, **Then** Y's requests are not affected.
3. **Given** requests without a credential, or with a rejected credential, **When** one network address exceeds the anonymous limit, **Then** further requests from that address are refused with the same error, and other addresses are not affected.
4. **Given** the liveness and readiness checks, **When** they are called often by the hosting platform, **Then** they are never refused for overuse.
5. **Given** an operator changes the limits in configuration, **When** the service restarts, **Then** the new limits apply.

---

### User Story 6 - Only approved websites can call the service from a browser (Priority: P3)

The service answers browser calls only from websites on a configured list. A page on any other site cannot read the service's responses from a user's browser, even if the user is signed in.

**Why this priority**: Browser clients arrive with the frontend features. Setting the rule now, with sign-in, prevents an unsafe "allow everyone" default from being shipped.

**Independent Test**: Send browser-style cross-site requests, including the preliminary permission check browsers send, from a listed and an unlisted website.

**Acceptance Scenarios**:

1. **Given** a website on the configured list, **When** a browser on that site calls the service, **Then** the response permits the browser to read it.
2. **Given** a website not on the list, **When** a browser on that site calls the service, **Then** the response carries no permission for that site, so the browser blocks the page from reading it.
3. **Given** no websites are configured, **When** any cross-site browser call arrives, **Then** no site is permitted.
4. **Given** a configuration that would allow every website while also allowing credentials, **When** the service starts, **Then** it refuses to start and names the faulty setting.

---

### Edge Cases

- A credential that becomes expired during a long request is still honoured for that request; the next request with it is refused.
- A credential whose organizer value is empty, not a valid identifier, or appears more than once is treated as naming no organizer ("forbidden").
- An organizer suspended while one of its users has a request in progress: that request completes; the user's next request is refused with "forbidden".
- A user whose credential carries several roles gets the combined permissions of those roles.
- Role names that the service does not recognise are ignored; if no recognised role remains, the user is "forbidden" for every organizer operation.
- A user removed from an organizer or given a new role in the identity provider keeps the old access until their current credential expires; the service does not keep its own list of users.
- The identity provider being unreachable does not stop the service from accepting credentials that can still be verified with previously fetched signing keys; readiness is not tied to the identity provider.
- A request that fails authentication or authorization still returns the correlation identifier and uses the standard error format, and is logged once without the credential's content.
- An update that changes nothing (same values as stored) still creates a new version and an "event updated" audit record with an empty list of changed fields.
- A rate-limited request does not reach business logic and writes no audit record.
- An audit-list page number beyond the last page returns an empty list with correct paging information, as for events.
- Audit records of a deleted event remain listable; deleting an item never removes its audit history.
- Audit records keep the actor's identifier and display name as they were at the time; a later name change in the identity provider does not alter them.
- Audit records never contain credentials or email addresses. Their only personal data is the actor's display name, plus whatever the audited item itself holds.
- A cross-site preliminary permission check from an unlisted website is answered without permission headers and is never counted as an authentication failure.

## Requirements *(mandatory)*

### Functional Requirements

**Authentication**

- **FR-101**: Every operation MUST require a valid credential unless it is explicitly marked public. In this feature only the liveness check, readiness check and API documentation page (where enabled) are public.
- **FR-102**: The service MUST accept credentials issued by one configured identity provider and meant for this service. The issuer and intended audience MUST come from settings, so a different identity provider can be used without changing code. Production MUST name a concrete identity provider; startup MUST fail if it is missing.
- **FR-103**: Missing, expired, wrongly signed, wrongly issued or wrongly addressed credentials MUST be refused with the standard "not authenticated" error before any business logic runs.
- **FR-104**: The current user MUST be identified from the credential, and that identity MUST be recorded as the actor on every created, updated or deleted item and audit record, replacing the fixed system actor of feature 001.
- **FR-105**: Developers MUST be able to obtain valid test credentials locally, for any user, organizer and role, without an external identity provider, following the README. This MUST work only in development and test environments.
- **FR-106**: The API description MUST declare the credential requirement on every protected operation and the "not authenticated" and "forbidden" responses, and the documentation page MUST let a developer supply a credential to try operations.

**Tenant isolation**

- **FR-107**: The current organizer MUST be taken only from the verified credential. Organizer identifiers sent in headers, query text, addresses or body fields MUST NOT influence which organizer a request acts for.
- **FR-108**: Every organizer-owned item MUST record its organizer, and every read, list, count, update and delete MUST be restricted to the current organizer automatically, in one central place. Bypassing this restriction MUST require an explicit, reviewed and tested justification. Items of another organizer MUST behave as "not found".
- **FR-109**: A valid credential that names no organizer, an organizer not on the service's organizer list, or a suspended organizer MUST be refused with the standard "forbidden" error for every organizer operation, and nothing is read or changed.
- **FR-128**: The service MUST keep a list of organizers, each with an identifier (the value the identity provider puts in credentials), a name and a status (active or suspended). Organizers are added, renamed, suspended and reactivated only through versioned setup scripts or schema changes; this feature offers no operations for it. Suspending an organizer MUST take effect on that organizer's next request, without a restart, and MUST NOT delete or change any of its data.

**Authorization**

- **FR-110**: Access MUST be granted by permissions, defined in one place and grouped into roles that the identity provider assigns. The mapping from roles to permissions MUST also live in one place. This feature defines the permissions "view events", "manage events" and "view audit trail", and these roles:

  | Role | View events | Manage events | View audit trail |
  |---|---|---|---|
  | Organizer administrator | Yes | Yes | Yes |
  | Event manager | Yes | Yes | No |
  | Door staff | Yes | No | No |

  Door staff gain check-in permissions in feature 006; later features add their own permissions to this table.
- **FR-111**: Each operation MUST require a named permission. Viewing events (fetch, list) requires "view events"; creating, updating and deleting events requires "manage events"; listing audit records requires "view audit trail". A user lacking the permission MUST get the standard "forbidden" error and nothing is read or changed.
- **FR-112**: The order of checks MUST be: authentication ("not authenticated"), then permission ("forbidden"), then organizer ownership ("not found"), so a response never reveals whether another organizer's item exists.
- **FR-113**: Automated tests MUST check, for every protected operation, "not authenticated" without a credential, "forbidden" without the required permission, and "not found" for another organizer's item.

**Audit trail**

- **FR-114**: Creating, updating and deleting an event MUST each write one audit record containing: organizer, actor (the user's identifier plus the display name from their credential at the time of the action, or the identifier alone if the credential carries no name; never an email address), action, item type, item identifier, time, outcome, correlation identifier and, for updates, the changed fields with old and new values. Later features add their own audited actions (price changes, refunds, user and permission management) to the same trail.
- **FR-115**: An audit record for a successful change MUST be saved in the same all-or-nothing step as the change: either both are saved or neither is. Only successful changes are recorded, so the outcome is always "succeeded" in this feature; the outcome field stays so later features can record other outcomes. Refused attempts (not authenticated, forbidden, not found, validation error, conflict, rate limited) MUST NOT write audit records and are visible in the logs only.
- **FR-116**: Audit records MUST be append-only: the service MUST offer no way to change or delete them, and stored records MUST be protected against change and removal by the storage rules, not only by the absence of an operation.
- **FR-117**: Audit records MUST belong to an organizer and be subject to the same organizer isolation as other organizer data.
- **FR-118**: Audit records MUST NOT contain credentials, passwords or secrets, and MUST be kept for at least the configured retention period (default: indefinitely; no automatic removal in this feature).
- **FR-127**: Users with "view audit trail" MUST be able to list their own organizer's audit records page by page (default page size 20, maximum 100, paging information in `meta`), newest first with ties broken by identifier. The list MUST support filtering by item type, item identifier, actor, action and a time range; any other filter or sort field MUST be rejected with a validation error. Listing is read-only and MUST NOT itself write an audit record.

**Rate limiting**

- **FR-119**: The service MUST limit how many requests each signed-in user (or, for requests without a valid credential, each network address) can send within a time window. A request whose credential is rejected (expired, wrongly signed, wrongly issued or wrongly addressed) counts against its network address under the anonymous limit, exactly like a request with no credential. Limits MUST come from configuration, with defaults of 100 requests per minute per user and 30 requests per minute per anonymous address.
- **FR-120**: A request over the limit MUST be refused with the standard "too many requests" error, including the number of seconds to wait before retrying, and MUST NOT reach business logic.
- **FR-121**: The liveness and readiness checks MUST NOT be rate limited. Individual operations MAY set stricter limits later (for example ticket purchase in feature 004).

**Cross-site browser access**

- **FR-122**: The service MUST allow cross-site browser calls only from websites on a configured list (default: empty). Calls from other websites MUST receive no cross-site permission.
- **FR-123**: The service MUST refuse to start if the configuration allows every website together with credentials.

**Carry-over from feature 001**

- **FR-124**: A versioned schema change MUST add the feature 001 default organizer to the organizer list as an active, named organizer, keeping its identifier, so its existing events stay attached to it without data loss. The "default organizer" setting MUST be removed afterwards.
- **FR-125**: Responses to authenticated requests MUST be marked as not cacheable. Errors raised by authentication, authorization, rate limiting and cross-site checks MUST use the standard error format with trace and correlation identifiers, and MUST be logged without credential content.
- **FR-126**: Event business rules, event operations and their response shapes from feature 001 MUST stay unchanged apart from requiring a credential and recording the real actor.

### Key Entities

- **Organizer (tenant)**: The business that owns data. Stored by the service with an identifier (matching the one carried in users' credentials), a name and a status (active or suspended). Every organizer-owned item refers to it. There is no sign-up flow or management operation in this feature; organizers are added by setup scripts, and their users are set up in the identity provider.
- **User**: A person signed in through the identity provider, known by its stable identifier there, belonging to exactly one organizer per credential, with one or more roles. Not stored by the service except as the actor on records.
- **Role**: A named bundle of permissions assigned in the identity provider (for example Organizer administrator, Event manager, Door staff).
- **Permission**: A single allowed action (for example "view events", "manage events", "view audit trail"), defined once in the service and required by each operation.
- **Audit record**: An append-only entry: organizer, actor (identifier and display name at the time), action, item type, item identifier, time, outcome, correlation identifier, and changed fields with old and new values where relevant.
- **Event** (from feature 001): now owned by a real organizer and stamped with real users as creator, updater and deleter.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-101**: In automated tests with two organizers, 0 of their events are visible to, countable by, or changeable by the other organizer, across every event operation and every way of sending another organizer's identifier.
- **SC-102**: 100% of protected operations are covered by automated tests for "not authenticated", "forbidden" and "other organizer's item → not found".
- **SC-103**: 100% of successful event creates, updates and deletes have exactly one matching audit record, and 0 failed changes leave a "succeeded" audit record, verified by automated tests.
- **SC-104**: 0 operations exist that change or remove audit records, and a direct attempt to change or remove one in storage is refused.
- **SC-105**: After a user exceeds their limit, 100% of further requests in the same window are refused with a retry time, while another user's requests succeed in 100% of tests.
- **SC-106**: A cross-site browser call from an unlisted website receives no cross-site permission in 100% of tests.
- **SC-107**: With sign-in, permission checks and audit records in place, 95% of event list and single-event requests still complete in under 1 second with 10,000 events stored on a developer machine (the feature 001 target).
- **SC-108**: A new developer can obtain a local test credential and call an event operation through the documentation page in under 10 minutes using only the README.
- **SC-109**: All events created before this feature remain available to their organizer after deployment (0 lost events).
- **SC-110**: An organizer administrator can find the record of a given event change (who, what, when) with one filtered audit-list request, and with 10,000 audit records stored, 95% of audit-list requests complete in under 1 second on a developer machine.

## Assumptions

- **Identity lives in the identity provider.** The service stores no passwords or user accounts. User invitations and role assignment happen in the identity provider. The service keeps only a minimal organizer list (identifier, name, status) maintained by setup scripts; organizer sign-up and self-service user or organizer management are out of scope.
- **One organizer per credential.** A person who works for two organizers uses a separate credential for each. A platform-wide (cross-organizer) administrator is out of scope.
- **Roles arrive in the credential**, and the service maps roles to its permissions in one place. Permission changes take effect when the user's credential is next issued.
- **"Not found" over "forbidden" for other organizers' items**, so existence is never disclosed (project rule).
- **Rate-limit defaults** (100 per minute per user, 30 per minute per anonymous address) are starting values for MVP traffic and are tuned per environment through configuration.
- **Limits are counted per running instance** of the service. A limit shared across several instances needs the shared cache planned for Phase 2.
- **No browser client exists yet.** The frontend apps (features 008–010) call the service from their own servers, so the allowed-websites list starts empty and is filled when a browser client needs it.
- **Audit scope in this feature** is event create, update and delete. Order refunds, price changes and user/permission management are audited by the features that introduce them.
- **Service-to-service credentials** for door scanners and reseller partners (`SEC-03`) are Phase 2 and out of scope; this feature handles signed-in people only, but permission checks are designed so machine clients can be added later.
- **Checklist items delivered**: `SEC-01`, `SEC-02`, `SEC-06`, `SEC-07`, `TST-04`, `API-11`, `API-12`, plus the security-scheme part of `API-03` deferred from feature 001.
- **Out of scope**: venues, ticket types, orders, tickets, check-ins (features 003–006), organizer or user management screens and endpoints, and the Phase 2 adapters.
