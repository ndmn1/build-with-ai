# Feature Specification: Check-In

**Feature Branch**: `006-check-in`

**Created**: 2026-12-05

**Status**: Draft

**Input**: User description: "Check-in: door staff validate attendee tickets by QR code at an event, with tenant-scoped, audited, idempotent check-in and duplicate-scan handling."

## Clarifications

### Session 2026-12-05

- Q: Should a ticket checked in and then refunded still count as issued and as checked in in the attendance summary? → A: Yes. It stays in both counts; "not yet" counts only valid tickets not checked in.
- Q: When a scan fails for several reasons at once, which refusal is shown? → A: First of: code not recognized; event deleted or period closed; different event; already checked in; void.
- Q: Can any door staff check in for any event of their organizer, or only assigned events? → A: Any event of their organizer; per-event staff assignment is out of scope.

## User Scenarios & Testing *(mandatory)*

Actors in this feature:

- **Door staff**: a person who works for one organizer and stands at the entrance of an event. They scan each attendee's ticket and need an answer in a moment: let this person in, or not, and why. They sign in through the same identity provider as other organizer users, with the role "door staff" (features 002 and 004 rules apply unchanged).
- **Organizer administrator** and **event manager**: they follow how many people have come in and look back at who was checked in, when and by whom.
- **Attendee**: shows a ticket at the door. They never call this feature; they see its result only as being let in or turned away.
- **Developer / operator**: builds, runs and supports the service.

Terms used in this spec:

- **Ticket code**: the unguessable code printed in the QR code of a ticket (issued by feature 004, shown as a QR code by feature 009). Door staff send the scanned code to the service.
- **Check-in**: the recorded fact that one ticket was used to enter one event, once, at a given time, by a given staff member.
- **Duplicate scan**: scanning a ticket that is already checked in, whether by accident, by a second person with a copy of the same ticket, or because a scanner resent a request.
- **Request key**: a unique value the scanner sends with each check-in request, so that sending the same request again (for example after a dropped connection) has no further effect (as in feature 004).
- **Gate**: an optional free-text label for the entrance where the scan happened (for example "North door"), so organizers can see where people came in.

### User Story 1 - Door staff check in a valid ticket (Priority: P1)

Door staff scan an attendee's QR code. The service looks the ticket up in the staff member's own organizer, confirms it is a valid ticket for this event, records the check-in, and answers "admitted" with what the staff member needs to see (ticket type, event, time). The attendee walks in.

**Why this priority**: This is the whole point of the product on the day of the event. Without a trustworthy check-in, every ticket sold earlier is worth less. Every other story in this feature builds on one successful check-in.

**Independent Test**: Issue a ticket through a paid order, check it in as door staff, and check that the ticket is shown as checked in and one check-in record exists with the right event, ticket, staff member and time.

**Acceptance Scenarios**:

1. **Given** a valid ticket for an event of the staff member's organizer, **When** door staff check it in for that event, **Then** the response is "admitted" with the ticket's type, the event and the check-in time, and the ticket shows as checked in from then on.
2. **Given** a ticket whose order was refunded (so the ticket is void), **When** door staff scan it, **Then** the response is a refusal saying the ticket is void, and no check-in is recorded.
3. **Given** a ticket code that does not exist, or is malformed, **When** door staff scan it, **Then** the response is a refusal saying the code is not recognized, and no check-in is recorded. The answer is the same for a code that belongs to another organizer, so no other organizer's ticket is ever revealed.
4. **Given** a valid ticket for event B, **When** door staff check it in for event A of the same organizer, **Then** the response is a refusal saying the ticket is for a different event (naming that event), and no check-in is recorded.
5. **Given** an event that is deleted, or whose check-in period (see FR-503) is not open yet or has closed, **When** door staff scan a ticket for it, **Then** the response is a refusal saying check-in is not open for this event, with the period, and no check-in is recorded.
6. **Given** a signed-in user without the permission to check in (an event manager or an attendee), **When** they try to check a ticket in, **Then** the response is the standard "forbidden" error; a request with no valid credential gets "not authenticated" first (feature 002 order of checks).

---

### User Story 2 - A repeated scan never admits twice (Priority: P1)

The same ticket is scanned a second time. If it is the scanner resending the very same request because the first answer was lost, the staff member gets the same "admitted" answer as the first time. If it is a new scan of a ticket already used, the staff member gets a clear "already checked in" refusal showing when, where and by whom the ticket was first scanned, so they can decide what to do at the door. Either way the ticket is checked in exactly once, even if two scanners scan it at the same moment.

**Why this priority**: Duplicate scans are the main fraud and error case at an entrance: a ticket photographed and shared, a double tap, a retry on a weak network. The project requires request keys on high-impact operations (`API07.IDEM`, `API-10`), and an organizer must be able to trust that one ticket means one entry.

**Independent Test**: Check in the same ticket twice with the same request key, twice with different keys, and from two scanners at the same moment; check that exactly one check-in exists and that each answer is the right one.

**Acceptance Scenarios**:

1. **Given** a check-in request with key K that succeeded, **When** the same staff member sends the same request with key K again within 24 hours, **Then** the response is identical to the first (same "admitted" answer, same check-in time) and no second check-in is recorded. The answer is marked as a repeat of an earlier request.
2. **Given** a ticket already checked in, **When** door staff send a new check-in request (new key) for it, **Then** the response is a refusal "already checked in" that states the time of the first check-in, its gate if any and the display name of the staff member who did it, and the first check-in is unchanged.
3. **Given** key K already used for one check-in request, **When** the same staff member sends a different request body with key K, **Then** the response is "unprocessable" and nothing is recorded.
4. **Given** two identical requests with key K sent at the same moment, **When** both arrive, **Then** one is processed and the other gets "conflict"; exactly one check-in exists.
5. **Given** two different scanners check in the same valid ticket at the same moment with different keys, **When** both requests finish, **Then** exactly one gets "admitted", the other gets "already checked in", and exactly one check-in exists.
6. **Given** a check-in request without a request key, **When** it is sent, **Then** the response is a validation error saying the key is required.
7. **Given** a check-in request that was refused (for example "already checked in") with key K, **When** it is repeated with key K, **Then** the same refusal is returned, even if circumstances have changed since.
8. **Given** key K used by staff member A, **When** staff member B sends a request with key K, **Then** B's request is processed as new; keys of different staff members never collide.

---

### User Story 3 - Organizers follow attendance and review check-ins (Priority: P2)

During and after the event, organizer users see how many people have been admitted out of the tickets issued, and can page through the check-ins of an event: which ticket, when, at which gate, by whom. Door staff can look up a single ticket to see whether it is checked in, so they can settle a dispute at the door without scanning again.

**Why this priority**: Organizers need the count to manage the doors and the history to settle disputes and spot problems. The door works without it, so it comes after the check-in itself.

**Independent Test**: Check in several tickets of an event, then read the attendance summary and page through the history with filters; look up one checked-in and one unused ticket; check that another organizer's data is unreachable.

**Acceptance Scenarios**:

1. **Given** an event with 120 valid tickets of which 45 are checked in, **When** an organizer user reads the event's attendance summary, **Then** it shows 120 tickets issued, 45 checked in, 75 not yet, and the numbers per ticket type. Void tickets that were never checked in are not counted as issued; a ticket checked in and refunded afterwards stays counted as issued and as checked in.
2. **Given** an event with check-ins, **When** an organizer user lists its check-ins, **Then** they are returned newest first, page by page with paging information, each with the ticket, ticket type, time, gate and staff member's display name.
3. **Given** check-ins at two gates by two staff members, **When** an organizer user filters the list by gate, by staff member or by time range, **Then** only matching check-ins are returned.
4. **Given** a ticket, **When** door staff or an organizer user look it up by its code for an event, **Then** the response says whether it is valid, void or checked in (with the details of the check-in) and never changes anything.
5. **Given** organizers A and B each have events with check-ins, **When** a user of A lists check-ins, reads a summary or looks up a ticket, **Then** only A's data is reachable; B's events, tickets and check-ins are "not found" for A.
6. **Given** an event with no check-ins yet, **When** an organizer user reads its summary and list, **Then** the summary shows 0 checked in and the list is empty with correct paging information.

---

### Edge Cases

- A ticket of a paid order that is later refunded after it was checked in: the check-in stays on record, shown as checked in (a new scan gets "already checked in", per the refusal order in FR-502); the ticket is void from then on. Feature 004 decides refunds; this feature does not undo a check-in.
- A scan with surrounding spaces or upper/lower case differences in the ticket code that the code format treats as the same code is accepted as that code; anything else is "not recognized".
- A ticket code that is extremely long or contains control characters is refused as "not recognized" without being stored or written to logs in full.
- Door staff scan a ticket for an event of the same organizer that is the right event, but the staff member's role is revoked between two scans: the next scan gets "forbidden"; earlier check-ins remain.
- Many scanners checking in different tickets of one event at the same moment must not slow or block each other, and one slow request must not hold up the others.
- A scanner's clock is never used to decide the check-in time; the service records its own time.
- A staff member whose display name later changes in the identity provider: past check-ins keep the name recorded at the time (as for audit records, feature 002).
- A ticket type or event is renamed after a check-in: the check-in list shows current names; the audit record keeps the identifiers.
- A check-in request body naming an organizer, tenant or staff identifier: ignored; those always come from the credential, never from the request.
- Check-in while the service is shutting down: a request in progress either completes fully (check-in and audit record) or has no effect.
- The same ticket is scanned for the right event at an event whose check-in period has just closed: refused as in User Story 1, scenario 5; nothing is recorded.

## Requirements *(mandatory)*

### Functional Requirements

**Checking a ticket in**

- **FR-501**: Door staff MUST be able to check in a ticket by sending its ticket code and the event they are scanning for. The service MUST find the ticket only among the signed-in user's organizer's tickets, and MUST answer "admitted" with the ticket type, the event and the check-in time when the ticket is valid for that event.
- **FR-502**: A check-in MUST be refused, with a distinct, plain-words reason and no check-in recorded, when: the code is not recognized (including a code of another organizer, answered identically); the ticket is void; the ticket belongs to a different event of the organizer (the refusal names that event); the event is deleted; or the check-in period is not open (FR-503). Refusals MUST use the standard error format. When several reasons apply, the service MUST report the first of this order: code not recognized; event deleted or check-in period not open; ticket belongs to a different event; already checked in (FR-510); ticket void.
- **FR-503**: Check-in for an event MUST be open from a configured time before the event starts (default 4 hours) until a configured time after it ends (default 4 hours); both are configurable per service. Outside this period check-in MUST be refused with the period in the response. The period MUST be evaluated by the service's own clock.
- **FR-504**: A successful check-in MUST, in one all-or-nothing step with its audit record, record the check-in (ticket, event, organizer, time, staff member's identifier and display name, optional gate) and mark the ticket as checked in. A failure at any point MUST leave neither the check-in nor the audit record.
- **FR-505**: A check-in request MAY carry a gate label of at most 100 characters. Whitespace MUST be trimmed and an empty label MUST be stored as no gate. The gate is informational only and never affects whether a ticket is admitted.
- **FR-506**: A ticket MUST be checked in at most once. Checking in does not change the ticket's code, order, ticket type or event, and no operation in this feature MUST undo, edit or delete a check-in.

**Idempotency and duplicate scans**

- **FR-507**: A check-in request MUST carry a request key (feature 004 rules: 1–100 printable characters, new per user action, kept 24 hours by default). A request without a key MUST be refused with a validation error.
- **FR-508**: A repeated request with the same key and the same body from the same staff member MUST return the stored response (same status, body and check-in time) without recording anything, and MUST be marked as a repeat in the same way as in feature 004. This applies to refusals as well as to successes.
- **FR-509**: The same key with a different body MUST be refused as "unprocessable". A second request with the same key while the first is still running MUST get "conflict". Keys MUST be scoped to the staff member and organizer, so different callers never collide.
- **FR-510**: A new request (new key) for a ticket that is already checked in MUST be refused with "already checked in", stating the time of the first check-in, its gate if any and the display name of the staff member who recorded it. It MUST NOT change the first check-in and MUST NOT create another.
- **FR-511**: When several requests check in the same ticket at the same moment, exactly one MUST succeed and every other MUST get "already checked in" or "conflict" (when it carries the same key). The number of check-ins of a ticket MUST never exceed one, including under heavy parallel load.

**Looking up tickets, attendance and history**

- **FR-512**: Users with the "check in" or "view check-ins" permission MUST be able to look a ticket up by its code for a given event and see whether it is valid, void or checked in (with the check-in's time, gate and staff member's display name). A lookup MUST NOT change anything and MUST NOT need a request key.
- **FR-513**: Users with "view check-ins" MUST be able to read an event's attendance summary: tickets issued (void tickets that were never checked in excluded; a ticket checked in and refunded later stays counted), tickets checked in (equal to the number of check-in records), tickets not yet checked in (valid tickets without a check-in), and the same three numbers per ticket type. The numbers MUST agree with the check-in list at the moment of the request.
- **FR-514**: Users with "view check-ins" MUST be able to list an event's check-ins page by page, newest first with ties broken by identifier, default page size 20, maximum 100, paged by position rather than page number, with paging information in `meta`, so that no check-in is skipped or repeated when new ones arrive while paging. They MUST be filterable by gate, by staff member and by time range; unknown filter or sort fields MUST be refused with a validation error.
- **FR-515**: Another organizer's event, ticket or check-in MUST behave as if it does not exist for every operation in this feature, with the same "not found" answer as for an unknown identifier.

**Permissions**

- **FR-516**: This feature MUST add the permissions "check in" and "view check-ins" to the permission list and role table from features 002 and 004, defined and mapped in one place:

  | Role | Check in | View check-ins |
  |---|---|---|
  | Organizer administrator | Yes | Yes |
  | Event manager | No | Yes |
  | Door staff | Yes | Yes |
  | Attendee | No | No |

  Door staff keep their existing permissions (view events, venues and ticket types) and gain no permission to view orders, refund, or manage anything.
- **FR-517**: The order of checks from feature 002 MUST apply to every new operation: authentication ("not authenticated"), then permission ("forbidden"), then ownership ("not found"). Automated tests MUST check all three for every new operation.
- **FR-518**: Checking in MUST have its own rate limit per caller, from configuration, set high enough for a busy entrance (default 120 requests per minute per staff member), in addition to the general limit. A limited request MUST get the standard "too many requests" error with the time to wait, and records nothing.

**Audit trail and general**

- **FR-519**: Every successful check-in MUST write one audit record (item type "check-in") in the same all-or-nothing step as the check-in, with the ticket and event identifiers, the gate, and the actor, following the feature 002 audit rules. Refused scans (including duplicates) MUST NOT write audit records; they appear in the logs only, with the reason and the correlation identifier, and without the ticket code in full (FR-523).
- **FR-520**: Check-ins MUST follow the reference pattern set by events: time-ordered identifiers, recorded created time and actor, dedicated response shapes, the standard success envelope and error format, versioned schema changes and database constraints that make a second check-in of one ticket impossible even if the application checks are bypassed.
- **FR-521**: Every check-in query, summary and lookup MUST be scoped to the signed-in user's organizer, taken only from the validated credential. A request MUST NOT be able to name another organizer.
- **FR-522**: Development sample data MUST include checked-in tickets for the sample events, loadable repeatedly without duplicates, only in development and test environments.
- **FR-523**: Ticket codes are secrets that grant entry. They MUST be masked in logs, shortened to a recognizable prefix, and never appear in an error body for a ticket the caller cannot see. Buyer name and email MUST NOT appear in any response of this feature; door staff see the ticket type, not the buyer.

### Key Entities

- **Check-in**: the one use of one ticket to enter one event. Attributes: identifier, organizer, event, ticket, ticket type (as at the time), time, gate (optional), staff member's identifier and display name at the time, created time and actor. Never changed or deleted by this feature.
- **Ticket** (from feature 004): gains a "checked in" state derived from its check-in, alongside "valid" and "void". A void ticket cannot be checked in; a checked-in ticket that is later voided keeps its check-in.
- **Attendance summary**: a read-only view of one event: tickets issued, checked in and not yet, in total and per ticket type. Issued = valid tickets + checked-in tickets (including those refunded after check-in).
- **Request key record** (from feature 004): reused for check-in requests: the caller, key, a fingerprint of the request body, the stored response and its expiry.
- **Audit record** and **Permission** (from feature 002): gain the item type "check-in" and the permissions "check in" and "view check-ins".
- **Event** and **Ticket type** (from features 001 and 003): read only here; check-in never changes them.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-501**: In automated tests with 100 simultaneous check-in requests for each of 50 tickets (different keys), repeated 20 times, exactly 1 check-in exists per ticket every time, exactly 1 request per ticket is admitted and every other gets "already checked in" (0 tickets admitted twice).
- **SC-502**: In automated tests, 100% of repeated requests with the same key produce no second check-in and return the first response; 100% of keys reused with a different body are refused; 100% of check-in requests without a key are refused.
- **SC-503**: Door staff get an answer (admitted or a plain-words refusal) in under 1 second for 95% of check-ins, with 5,000 tickets issued for the event and 20 scanners working at once on a developer machine.
- **SC-504**: In automated tests with two organizers, 0 tickets, check-ins, summaries or events of one organizer are visible to, countable by, or checkable by the other; every such attempt gets the same answer as an unknown identifier.
- **SC-505**: 100% of new operations are covered by automated tests for "not authenticated", "forbidden" and "someone else's data → not found".
- **SC-506**: 100% of successful check-ins have exactly one matching audit record with actor and time, and 0 refused scans have one.
- **SC-507**: 0 full ticket codes and 0 buyer names or email addresses are found in logs or in any response of this feature after the full automated test run.
- **SC-508**: After any mix of check-ins, the attendance summary's "checked in" equals the number of check-in records and its "not yet" equals the number of valid tickets without a check-in, in 100% of automated checks, including during parallel check-ins.
- **SC-509**: A door staff member can go from a scanned code to a decision with 1 request, using only the API documentation page.

## Assumptions

- **Scanners are staff members' apps.** The door check-in app (feature 010) and any other scanner call the service as a signed-in door staff user. Machine-to-machine access for scanner devices (`I03`, client credentials) is Phase 2 (`SEC-03`) and out of scope here; the design must not prevent adding it.
- **The scanner sends the scanned ticket code and the event it is working for.** Choosing the event happens once in the scanner app; the service does not guess the event from the code, so a ticket for the wrong event gives a helpful refusal instead of a silent admit.
- **Door staff are organizer-wide.** Any door staff member can check in for any event of their organizer; assigning staff to individual events is out of scope and can be added later without changing the check-in contract.
- **One ticket, one entry.** Re-entry, exit scans, multi-day passes and per-ticket-type entry limits are out of scope.
- **Check-in period of 4 hours before and 4 hours after the event** are configurable defaults chosen so door staff can open early and late arrivals are handled. Scans outside the period are refused; organizers wanting different periods change the service settings, not per-event values.
- **No undo.** Reversing a mistaken check-in, manual override of a refusal and admitting a person without a ticket are out of scope; they would need their own audit rules.
- **Refused scans are logs, not audit records**, consistent with feature 002 ("successful changes only"). Duplicate scans are visible to door staff in the answer and to operators in the logs; an organizer-facing list of refused attempts is out of scope and can be added later if fraud review needs it.
- **Attendance is read on demand.** The summary and list are computed from stored data when requested; live counters pushed to screens are Phase 2 (`INT-07`).
- **Offline scanning is out of scope.** Check-in needs a connection to the service; revisiting this is already noted for the check-in app form (`FE04`). Request keys make resending after a lost connection safe.
- **No QR image handling.** The service receives the code the QR code contains; reading the camera image is the check-in app's job (feature 010).
- **Check-in history is paged by position, not by page number** (`API08`: cursor for check-in history), because new check-ins arrive while someone pages through the list.
- **Checklist items exercised**: `API-10` (request keys on check-in), `SEC-06` (tenant isolation), `SEC-07` (check-in is an audited action), plus `API-09`, `API-11`, `DAT-04`, `DAT-05`, `SEC-02`, `SEC-05`, `TST-04`.
- **Out of scope**: attendee self check-in, notifications to attendees, ticket transfer, guest lists and walk-up sales, printing badges, and reporting beyond the attendance summary and check-in list.
