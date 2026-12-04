# 0022. Check-in as an append-only record, derived ticket state and a ticket lock

- Status: Accepted
- Date: 2026-12-05
- Feature: 006-check-in
- Related: R82, R83, R92; FR-504, FR-506, FR-511, FR-520; SC-501, SC-508; DAT-05

## Context

A ticket may be used once, however many scanners meet it at the same moment, and a check-in must stay true even if the order is
refunded later. Feature 004 owns the ticket's status (`valid` or `void`) and locks and updates ticket rows in a refund.

## Decision

- **`CheckIn` is its own aggregate** (`check_ins`), one row per used ticket, with a snapshot of the event, ticket type name, gate,
  and staff member id and name. "Checked in" is **derived** by joining on `check_ins.ticket_id`. The `tickets` and `orders`
  tables are never written by a check-in, so there is one source of truth and the attendance summary's "checked in" is the
  number of check-in rows by construction (SC-508).
- **Two layers keep it single.** In one transaction the service takes the ticket row `FOR UPDATE` (a raw, tenant-named
  statement, see plan "Complexity Tracking"), looks for a check-in, re-reads the ticket status and inserts. A parallel scan of the
  same ticket waits on the lock, then sees the committed check-in and answers "already checked in" with its details. The unique
  index `ux_check_ins_ticket_id` makes a second row impossible even if the code were bypassed; a violation that still reaches the
  handler is a 409 with a fixed detail.
- **Lock order** is event (read) then ticket. No order lock is taken, so a check-in never waits for a purchase, and a refund
  that voids the ticket and a check-in of the same ticket meet on the ticket row only: whichever commits first decides, with no
  deadlock.
- **Append-only in the database.** A trigger (`check_ins_append_only`) refuses `UPDATE` and `DELETE`, as the audit table's triggers
  do. One change is allowed: `ticket_type_id` going from a value to `NULL` with every other column unchanged. That is the foreign
  key's own `ON DELETE SET NULL` when a ticket type is removed, and the snapshot name stays.

## Alternatives considered

- **A `checked_in_at` column on `tickets`.** Rejected: two writers on a row feature 004 locks, two sources of truth, and a clash
  when a checked-in ticket is voided later.
- **A new ticket status `checked_in`.** Rejected: "checked in and later refunded" needs both facts.
- **Only the unique index.** Rejected: the loser gets a violation and needs a second query in a new transaction to build its answer.
- **Block all updates, no `SET NULL` exception.** Rejected: deleting a ticket type would fail on the foreign key's own update
  (found by a test; a type with sold tickets cannot be deleted through the API, so the path is a safety net).

## Consequences

- A refund and the check-in history never contradict each other; a refunded ticket that was used still shows as used.
- The ticket lock is the one raw SQL statement in the feature and is covered by tenant-isolation and race tests.
- A mistaken check-in cannot be undone by any operation of the API (FR-506); a correction is a manual database action.
