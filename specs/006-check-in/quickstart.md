# Quickstart: validating Check-In

**Feature**: 006-check-in

This guide shows that the feature works end to end once it is implemented. The rules are in
[contracts/](contracts/) and the entities in [data-model.md](data-model.md). Commands run from `backend/`.
It assumes the setup of the [004 quickstart](../004-orders-purchase/quickstart.md) (PostgreSQL up, tokens `$ADMIN`,
`$MANAGER`, `$ADA`, `$BOB`, a second organizer's admin token `$ADMIN2`, an event `$E`, a ticket type `$GA`, and the
helpers `call`, `key`, `jwt`) and `Payments:Provider = Simulated`. Add a door-staff token and the helpers below.

```bash
DOOR=$(jwt door-staff dana "Dana Door")           # role door-staff, display name Dana Door
paid()  { O=$(call $ADA -X POST $API/me/orders -H "Idempotency-Key: $(key)" \
          -d "{\"eventId\":\"$1\",\"buyerName\":\"Ada Attendee\",\"buyerEmail\":\"ada@example.com\",\"lines\":[{\"ticketTypeId\":\"$GA\",\"quantity\":1}]}" | jq -r .data.id)
          call $ADA -X POST $API/me/orders/$O/pay -H "Idempotency-Key: $(key)" -d '{"paymentToken":"tok_success"}' \
          | jq -r '.data.tickets[0].code'; }
scan()  { call $DOOR -X POST $API/events/$E/check-ins -H "Idempotency-Key: ${3:-$(key)}" \
          -d "{\"ticketCode\":\"$1\",\"gate\":\"${2:-North door}\"}"; }
audit() { docker compose exec -T postgres psql -U acme -d acme_ticketing -tA -c "$1"; }
```

The event must be inside its check-in period. Use the sample event that starts today, or set
`CheckIn__OpenBeforeStartMinutes=100000` for a future event.

## 1. Check a valid ticket in (US1-1, FR-501, FR-504, SC-506)

```bash
T1=$(paid $E)
scan $T1 | jq '{status: .status, data}'
audit "select count(*) from check_ins where ticket_id=(select id from tickets where code='$T1')"
audit "select action, item_type, actor_id from audit_records where item_type='check-in' order by created_at desc limit 1"
```

Expected: 201 with `ticketTypeName`, `eventTitle`, `checkedInAt`, `gate` "North door" and `staffName` "Dana Door"
(no buyer name, email or full code); 1 check-in row; audit row `check-in.admitted` / `check-in` / `dana`.

## 2. Refusals record nothing (US1-2 to 5, FR-502)

```bash
scan ZZZZZZZZZZZZZZZZZZZZZZZZZZ | jq '{status, type}'                  # 404 ticket-code-not-recognized
scan $(paid $OTHER_EVENT) | jq '{status, type, ticketEventTitle}'      # 422 ticket-for-different-event
call $ADMIN2 -X POST $API/events/$E/check-ins -H "Idempotency-Key: $(key)" -d "{\"ticketCode\":\"$T1\"}" | jq '{status, type}'
                                                                       # 404 not-found (foreign organizer's event)
audit "select count(*) from check_ins"
audit "select count(*) from audit_records where item_type='check-in'"
```

Expected: the three answers above; the two counts unchanged by the refusals (the first scan's 1 and 1). A refund of
an unscanned ticket's order, then a scan, gives 422 `ticket-void`. An event outside its period gives 422
`check-in-not-open` with `opensAt` and `closesAt`.

## 3. A repeat never admits twice (US2, FR-507 to FR-510)

```bash
K=$(key); T2=$(paid $E)
scan $T2 "North door" $K | jq '{status, checkedInAt: .data.checkedInAt}'     # 201
scan $T2 "North door" $K -i | grep -i idempotency-replayed                    # same body, Idempotency-Replayed: true
scan $T2 "North door" | jq '{status, type, checkedInAt, staffName}'          # new key: 422 ticket-already-checked-in
call $DOOR -X POST $API/events/$E/check-ins -H "Idempotency-Key: $K" -d "{\"ticketCode\":\"$T1\"}" | jq '{status, type}'
                                                                              # same key, other body: 422 idempotency-key-reused
call $DOOR -X POST $API/events/$E/check-ins -d "{\"ticketCode\":\"$T2\"}" | jq '{status}'    # no key: 400
audit "select count(*) from check_ins where ticket_id=(select id from tickets where code='$T2')"   # 1
```

Expected: as commented. Repeating the refused request with its own key returns the same refusal.

## 4. Two scanners at once (US2-4, US2-5, FR-511, SC-501)

```bash
T3=$(paid $E)
for i in $(seq 1 20); do scan $T3 "Gate $i" > /tmp/scan_$i.json & done; wait
jq -r '.status // .type' /tmp/scan_*.json | sort | uniq -c
audit "select count(*) from check_ins where ticket_id=(select id from tickets where code='$T3')"
```

Expected: 1 `201` (shown as no `type`) and 19 `ticket-already-checked-in`; 1 row.

## 5. Attendance and history (US3, FR-513, FR-514)

```bash
call $MANAGER $API/events/$E/attendance | jq .data
call $MANAGER "$API/events/$E/check-ins?pageSize=2" | jq '{n: (.data|length), meta}'
CUR=$(call $MANAGER "$API/events/$E/check-ins?pageSize=2" | jq -r .meta.nextCursor)
scan $(paid $E) "South door" >/dev/null                                       # a new check-in while paging
call $MANAGER "$API/events/$E/check-ins?pageSize=2&cursor=$CUR" | jq '.data[].id'     # no row repeated or skipped
call $MANAGER "$API/events/$E/check-ins?gate=north%20door&staffId=dana" | jq '.data|length'
call $MANAGER "$API/events/$E/check-ins?sort=gate" | jq '{status}'            # 400: unknown parameter
call $DOOR -X POST $API/events/$E/ticket-lookups -d "{\"ticketCode\":\"$T1\"}" | jq .data
call $ADA $API/events/$E/attendance | jq '{status}'                           # 403
```

Expected: `issued = checkedIn + notYet`, `checkedIn` equal to the number of rows in `check_ins` for the event; newest
first with `nextCursor`/`hasMore`; the lookup shows `checkedIn` with time, gate and "Dana Door"; the manager gets
200 for reads and 403 for `POST …/check-ins`.

## 6. Isolation, secrecy and the backstop (SC-504, SC-507, FR-520)

```bash
call $ADMIN2 $API/events/$E/check-ins | jq '{status}'                         # 404, same as an unknown id
audit "insert into check_ins (id, tenant_id, event_id, ticket_id, ticket_type_name, checked_in_at, staff_id, version, created_at, created_by, updated_at, updated_by) \
  select gen_random_uuid(), tenant_id, event_id, ticket_id, ticket_type_name, now(), 'x', 1, now(), 'x', now(), 'x' from check_ins limit 1" 2>&1 | tail -1
audit "update check_ins set gate='x'" 2>&1 | tail -1
audit "delete from check_ins" 2>&1 | tail -1
```

Expected: 404; the raw second insert fails on `ux_check_ins_ticket_id`; the update and the delete are refused by the
append-only trigger. The service log contains `CheckInRefused` lines with a 4-character prefix and no full ticket
code, buyer name or email.

## 7. Automated checks

```bash
dotnet test -c Release --filter "FullyQualifiedName~CheckIn|FullyQualifiedName~Attendance|FullyQualifiedName~TicketLookup"
dotnet test tests/Acme.Ticketing.IntegrationTests -c Release --filter "Category=Performance&FullyQualifiedName~CheckIn"   # SC-503, local only
dotnet ef migrations has-pending-model-changes --project src/Acme.Ticketing.Infrastructure --startup-project src/Acme.Ticketing.Api
```

Expected: all pass, 0 warnings, no pending model changes. `docs/compliance-report.md` has evidence rows for the
exercised items, with their implementing files and covering tests.
