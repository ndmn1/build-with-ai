# Research: Check-In

**Feature**: 006-check-in | **Date**: 2026-12-05

Decisions R82–R96 continue the numbering of 005 (R81 was the last). No `NEEDS CLARIFICATION`
remained after `/speckit-clarify`; these are the design choices the spec leaves open.

## R82. Check-in is its own append-only record; "checked in" is derived (FR-504, FR-506, FR-520)

**Decision**: A new aggregate `CheckIn` (table `check_ins`) holds the one use of one ticket. A ticket's
"checked in" state is derived by joining on `check_ins.ticket_id`. The `tickets` table, its status
(`valid` / `void`) and the order aggregate don't change.

**Rationale**: Feature 004 owns ticket status and voids tickets only in a refund. A stored
"checked in" status on the ticket would need a second write to a row 004 locks and updates, and would
make "ticket checked in and later voided" a status clash (the spec needs both facts). Deriving it keeps
one source of truth, so the summary's "checked in = number of check-in records" (SC-508) is true by
construction. It also leaves 004's order queries and refund path untouched.

**Alternatives**: a `checked_in_at` column on `tickets` (two sources of truth, a refund and a
check-in would contend for the same row, and "voided after check-in" needs a second column); a new
`TicketStatus.CheckedIn` (loses the void-after-check-in fact and changes a 004 enum and its CHECK
constraint).

## R83. How a ticket is checked in once (FR-506, FR-511, SC-501)

**Decision**: Two layers.
1. **Application**: in one transaction, take the ticket row `FOR UPDATE` (tenant-scoped raw SQL), look
   for a check-in with that `ticket_id`, and refuse "already checked in" if one exists; otherwise
   insert. A parallel scan of the same ticket waits on the lock and then sees the committed check-in.
2. **Database**: a unique index `ux_check_ins_ticket_id` makes a second row impossible even if the
   application check is bypassed (FR-520). A unique violation that still reaches the handler maps to
   409 (`DAT-05`), and a test inserts a second row directly to prove the constraint.

**Rationale**: With the lock, the losing request answers "already checked in" with the first check-in's
details inside the same transaction, as the spec requires. Using only the unique index, the loser would
get a violation and would need a second query in a fresh transaction to build its answer. The lock is on
one ticket row, so scanners of different tickets never wait for each other (edge case "must not slow or
block each other").

**Deadlocks**: a refund locks the order and updates its tickets. A check-in locks only a ticket and
never an order. There is no cycle, and whichever commits first wins: a refund after a check-in leaves
the check-in on record, a check-in after a refund sees `void`.

**Alternatives**: `INSERT … ON CONFLICT (ticket_id) DO NOTHING RETURNING` (no lock and no wait, but the
void check and the already-checked-in lookup then race with the insert, and the audit record would
depend on the row count); serializable isolation (retries and aborts under the SC-501 load);
optimistic concurrency on the ticket (the ticket row is not changed by check-in).

## R84. Refusal statuses: 404 and 422, never 409 (FR-502, FR-508, US2-7)

**Decision**: Check-in refusals use `application/problem+json` with distinct `type`s:

| Reason | Status | `type` suffix |
|---|---|---|
| Code not recognized | 404 | `ticket-code-not-recognized` |
| Event deleted or period not open | 422 | `check-in-not-open` |
| Ticket for a different event | 422 | `ticket-for-different-event` |
| Already checked in | 422 | `ticket-already-checked-in` |
| Ticket void | 422 | `ticket-void` |

Unknown or another organizer's event in the route is the plain 404 `not-found`. Each refusal carries
extension members for what door staff need (contracts/check-ins-api.md).

**Rationale**: The idempotency middleware (004 R57) keeps 2xx and 4xx answers except 409, and releases
the key on 409 and 5xx. US2-7 requires a refused request to replay as the same refusal, so a refusal
must not be 409. 422 is the right class (understood, but not processable in the current state), and 422
for a reused key already has its own `type`, so clients tell them apart by `type`. Code not recognized is
404 so it matches the answer for another organizer's code (US1-3).

**Alternatives**: 409 for "already checked in" (the natural reading, but the middleware would release
the key and the repeat would be processed again, breaking FR-508); changing the middleware to store
409 (would also store its own in-progress 409s and change 004's tested behaviour); a 200 with a
`result` field (violates `API-15`: an error must not be a 200).

## R85. Order of the checks and the event lookup (FR-502, FR-515)

**Decision**: One method fixes the order: (1) code not recognized, (2) event, (3) different event,
(4) already checked in, (5) void. For the event: not found in the organizer, or unknown → 404;
soft-deleted, or the period closed or not open → `check-in-not-open`.

To see a soft-deleted event, the event query turns off the `SoftDeleteFilter` only
(`IgnoreQueryFilters([SoftDeleteFilter])`, as `OrderRepository` already does) and keeps the tenant
filter. Steps 1–3 happen before the ticket lock; only step 4 locks.

**Rationale**: It follows the clarified order exactly and means a foreign event can never be probed:
it is 404 like an unknown id. Step 2 follows step 1 as the spec orders it, so a bad code for a foreign
event answers "code not recognized", which is also a 404.

**Period**: `StartsAt − OpenBeforeStart ≤ now ≤ EndsAt + CloseAfterEnd` using `TimeProvider`. Both edges
are inclusive. The refusal carries `opensAt` and `closesAt`.

## R86. Ticket code normalization and masking (FR-523, edge cases)

**Decision**: `TicketCodeFormat.TryNormalize` trims, upper-cases (invariant) and applies Crockford's
aliases (`O`→`0`, `I`/`L`→`1`), then requires 26 characters from the Crockford alphabet. Anything else
is "code not recognized" with no database query. A blank or missing `ticketCode` is a 400 validation
error; a long one or one with control characters is not a validation error but a refusal, and is never
stored or logged in full. `Mask` returns the first 4 characters plus `…`. `ticketCode` is added to the
masked field list, so a body that is logged for any reason shows it masked.

**Rationale**: The generator (004 R61) emits 128-bit Crockford Base32, a format whose own rules treat
those aliases as the same code, which is what the spec's edge case allows. Rejecting a malformed code
before the query saves a round trip and bounds the work for hostile input.

**Alternatives**: exact-match only (door staff typing a code by hand would get false refusals);
accepting hyphens or spaces inside the code (the format has none, so it would be inventing a rule).

## R87. Routes, the lookup as a POST, and the any-of policy (FR-501, FR-512, FR-517)

**Decision**:

| Operation | Route | Permission |
|---|---|---|
| Check in | `POST /api/v1/events/{eventId}/check-ins` (`Idempotency-Key`) | `check-ins:write` |
| List check-ins | `GET /api/v1/events/{eventId}/check-ins` | `check-ins:read` |
| Attendance summary | `GET /api/v1/events/{eventId}/attendance` | `check-ins:read` |
| Look a ticket up | `POST /api/v1/events/{eventId}/ticket-lookups` | `check-ins:write` or `check-ins:read` |

The event comes from the route, the code and gate from the body. A lookup is a `POST` with the code in
the body and no key, because a code is a secret that must not be in a URL, where proxies, access logs
and browser history keep it. The lookup changes nothing and the 200 says so in its contract.

The "either permission" rule is a policy named `check-ins:lookup` built from an assertion over the two
permission claims. It is a policy name only: it is not a permission in `RolePermissions`, so FR-516's two
permissions and its role table stay exact. `Permissions.All` stays the list of real permissions, and the
policy registration adds the any-of one beside them.

**Rationale**: Events are the only real owner of a check-in, so nesting is two levels (`API-02`).
`attendance` and `ticket-lookups` are explicit non-CRUD resources (`API-14`). A single-check-in GET is
not in the spec, so the 201 `Location` points at the list.

**Alternatives**: `GET …/tickets/{code}` (puts the secret in the URL, and logs and traces would record
it); a third permission for lookup (changes FR-516); one route `POST /check-ins` with the event in the
body (the event would not be part of the idempotency fingerprint's path, and ownership checks start from
the route in every other feature).

## R88. Cursor paging for the history (FR-514, `API08`)

**Decision**: A new `CursorPage<T>` in Application: `Items`, `PageSize`, `NextCursor`, `HasMore`. The
cursor is an opaque base64url string of the last row's `(checked_in_at, id)`. The query orders by
`checked_in_at DESC, id DESC` and asks for `pageSize + 1` rows with a keyset predicate
`(checked_in_at, id) < (@time, @id)`. The envelope filter gets one more branch that writes
`pageSize`, `nextCursor` (omitted on the last page) and `hasMore` into `meta`, and `EnvelopeMeta` gains
those two nullable properties. Query parameters are `cursor`, `pageSize` (default 20, max 100),
`gate`, `staffId`, `from`, `to`. The allow-list attribute that all list endpoints use refuses any other
parameter with 400, which covers unknown filter and sort fields (there is no `sort`: the order is fixed).
A malformed cursor is a 400 field error on `cursor`. `from` and `to` are UTC timestamps (strict binder,
as for events); `from` ≤ `to`; both bounds inclusive.

**Rationale**: New check-ins arrive while someone pages, and offset paging would skip or repeat rows
(spec assumption). A keyset on the same columns as the index needs no count query, so the list stays fast
as an event grows. This is the first cursor paging in the API; the public event feed (009) will reuse
`CursorPage<T>`.

**Alternatives**: offset paging with a total (skips and repeats, and counts on every page); a cursor
that is an ID only (UUID v7 is time-ordered, but `checked_in_at` is set by the service's own clock and
the two can differ slightly across servers, so the explicit pair is safer).

## R89. Attendance summary (FR-513, SC-508)

**Decision**: One grouped SQL/LINQ statement over the event's tickets, joined to `order_lines` (ticket
type id and name snapshot) and left-joined to `check_ins`:

- `issued` = tickets that are `valid` **or** have a check-in (so a void ticket that was checked in
  stays counted);
- `checkedIn` = tickets with a check-in (equal to the number of check-in rows of the event, because
  `ticket_id` is unique);
- `notYet` = `valid` tickets without a check-in.

The result is grouped by ticket type, with the total as the sum of the groups. Ticket types of the event
with no tickets appear with zeros. A group whose ticket type was deleted keeps its name snapshot.

**Rationale**: One statement is one snapshot under the default isolation level, so the three numbers
agree with each other in the same response, including during parallel check-ins (SC-508). The list is a
separate request and can differ by check-ins that arrived between the two, which the spec's "at the
moment of the request" allows.

**Alternatives**: three queries (the numbers could disagree under load); a counter table (a second source
of truth to keep in step on every check-in and refund).

## R90. Settings and the rate limit (FR-503, FR-518, `CB-04`)

**Decision**: New option section `CheckIn` with `OpenBeforeStartMinutes` (default 240) and
`CloseAfterEndMinutes` (default 240), each 0–10080 (one week), validated at startup, with a clear
message naming the key. The existing `RateLimiting` section gains `CheckIn` (`PermitLimit` 120,
`WindowSeconds` 60), keyed by the signed-in user like `Purchase`, applied with `[EnableRateLimiting]` on
the check-in action only, in addition to the global limit. Lookups and reads use the global limit.
Idempotency retention and lease settings are reused (`Idempotency` section).

**Rationale**: FR-518 asks for a check-in limit set high for a busy entrance and in configuration. The
limiter runs before the middleware, so a limited request records nothing and uses no key (as in 004).

## R91. Audit and logging of refusals (FR-519, SC-506)

**Decision**: `CheckIn` implements `IRecordsAuditEvents` with item type `check-in` and one entry,
`check-in.admitted`, raised by `CheckIn.Record`. Its changes are `ticketId`, `eventId` and `gate`
(omitted when none). The existing interceptor writes the record in the same save, with the staff member
as actor. Refused scans write no audit record: the service logs one structured line per refusal
(`CheckInRefused`) with the reason, the event id, the masked code prefix and the correlation ID (added
by the scope), at Information level. A `checkins` counter with a `result` tag (`admitted` or the reason)
is added to the existing meter.

**Rationale**: Audit is for successful changes only (002, spec assumption). Operators still see
duplicates and fraud attempts in the logs and metrics, without full codes (FR-523).

**Alternatives**: generic `IAuditable` created records (the action would be the generic `created`, and
the spec asks for an item type of check-in with a named action like 004's orders).

## R92. Constraints and append-only (FR-506, FR-520, `DAT-05`)

**Decision**: `check_ins` has a primary key, the foreign keys to `organizers`, `events` and `tickets`
(all `Restrict`), the unique index on `ticket_id`, check constraints (`gate` not blank and ≤ 100,
`staff_id` not blank), max lengths, and an `ux`/`ix` naming like the other tables. A database trigger
refuses `UPDATE` and `DELETE` on the table, as the audit table's triggers do (`FR-116`), so even a bypass
of the application can't change a check-in. The ticket type is stored as a snapshot (`ticket_type_id`
nullable with `SET NULL`, `ticket_type_name`), as order lines do (004 R56).

**Rationale**: FR-506 says no operation undoes, edits or deletes a check-in. The trigger makes that a
property of the data and not only of the code. A ticket type with sold tickets can't be deleted (003/004),
so `SET NULL` is a safety net, not an expected path.

## R93. Sample data (FR-522, `DAT-06`)

**Decision**: `DevDataSeeder` adds, for each sample event that has paid tickets, a check-in for up to two
valid tickets that don't have one, recorded as the sample door staff user at `now`, with gates "North
door" and "South door". It runs only in Development and Testing, and is idempotent through the unique
`ticket_id` (a ticket that already has a check-in is skipped, so loading again adds nothing). It builds
rows through `CheckIn.Record` (`A03`).

**Rationale**: It gives the 010 app and the quickstart something to list. It changes no order or
ticket.

## R94. Performance (SC-503)

**Decision**: A check-in is: 1 ticket-with-type query, 1 event query, then in one transaction the ticket
lock, 1 check-in lookup and 1 insert (with the audit insert in the same save). The ticket query uses the
unique code index. The list query uses `ix_check_ins_tenant_event_time (tenant_id, event_id,
checked_in_at DESC, id DESC)`. The attendance query reads the event's tickets through
`ix_tickets_tenant_id_event_id` (004). `CheckInPerformanceTests` (`Category=Performance`, local only)
seeds 5,000 tickets for one event and runs 20 scanners.

**Rationale**: Every statement is index-backed and the lock is per ticket, so the 1-second p95 has a wide
margin. The `gate` and `staffId` filters scan only within one event's index range, which is bounded by
the event's attendance.

## R95. Test strategy (`TST-01`–`TST-05`)

**Decision**: Unit tests for `CheckIn.Record`, `TicketCodeFormat`, the refusal order (every pair of
reasons), the period edges, gate trimming, the cursor codec and the role table. Integration tests on
Testcontainers: all scenarios of the three user stories; `CheckInConcurrencyTests` (SC-501, 100 requests ×
50 tickets × 20 rounds, and SC-508 summary checks during the run); `CheckInBackstopTests` (a second row
inserted by raw SQL fails on the unique index, and UPDATE and DELETE are refused by the trigger);
`CheckInPeriodTests` with `FakeTimeProvider`; cursor stability (rows added between pages are neither
skipped nor repeated); tenant isolation with two organizers (SC-504); the authorization matrix for the
4 operations (401, 403, 404) and the door-staff, manager and attendee columns (SC-505); a sensitive-data
scan over logs and responses (SC-507); rate limiting; audit counts (SC-506); migration and seed
idempotency; and OpenAPI. No architecture rule changes.

## R96. Shutdown and cancellation (edge case, `OBS-06`)

**Decision**: The write path runs inside `ExecuteInTransactionAsync` with the request token. A request
cut by a disconnect or by shutdown before commit rolls back whole, so it leaves neither a check-in nor an
audit record. After commit nothing else is awaited. The idempotency middleware already releases the key
when a client disconnects, and a repeat is processed again (004 R57). A check-in that committed but whose
answer was lost is replayed from the stored response when the key was completed, and otherwise answers
"already checked in" with the first check-in's details, which tells door staff the person is in.

**Rationale**: The spec's edge case, "completes fully or has no effect", is a direct property of one
transaction. No provider call or background step can leave it half done.
