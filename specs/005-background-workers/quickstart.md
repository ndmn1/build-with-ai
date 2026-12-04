# Quickstart: validating Background Workers

**Feature**: 005-background-workers

This guide shows that the feature works end to end once it is implemented. The rules are in
[contracts/](contracts/) and the entities in [data-model.md](data-model.md). Commands run from
`backend/`. It assumes the setup of the [004 quickstart](../004-orders-purchase/quickstart.md)
(PostgreSQL up, `$DEFAULT` and `$SECOND` organizer IDs, tokens `$ADMIN`, `$MANAGER`, `$ADA`, `$BOB`, an
event `$E` with a 25.00 EUR ticket type `$GA`, and the helpers `call`, `key`, `jwt`) and
`Payments:Provider = Simulated`.

Start the service with short times so nothing needs a long wait. Keep this terminal open: the job lines
are in its log.

```bash
Orders__HoldMinutes=1 Orders__PaymentGraceMinutes=1 Orders__StalePaymentSeconds=15 \
Payments__SimulatedSlowDelayMilliseconds=0 \
Jobs__OrderExpiry__IntervalSeconds=10 Jobs__PaymentSettlement__IntervalSeconds=10 Jobs__IdempotencyPurge__IntervalSeconds=30 \
dotnet run --project src/Acme.Ticketing.Api
```

```bash
place() { call $1 -X POST $API/me/orders -H "Idempotency-Key: $(key)" \
  -d "{\"eventId\":\"$E\",\"buyerName\":\"Ada Attendee\",\"buyerEmail\":\"ada@example.com\",\"lines\":[{\"ticketTypeId\":\"$GA\",\"quantity\":1}]}" | jq -r .data.id; }
pay()   { call $1 -X POST $API/me/orders/$2/pay -H "Idempotency-Key: $(key)" -d "{\"paymentToken\":\"$3\"}"; }
audit() { docker compose exec -T postgres psql -U acme -d acme_ticketing -tA -c "$1"; }
```

## 1. An unpaid order expires without anyone opening it (US1-1, FR-401, SC-401)

```bash
O1=$(place $ADA)
sleep 90                     # hold (1 min) ends, then the next 10-second run
audit "select status from orders where id='$O1'"
audit "select action, actor_id, outcome from audit_records where entity_id='$O1' order by created_at"
```

Expected: `expired` (read straight from the table, not through the API), and audit rows `order.placed` (by
`ada`) then `order.expired` by `system`. The log has a `JobRunCompleted` line for `order-expiry` with
`changed ≥ 1`. `call $MANAGER $API/events/$E/ticket-types/$GA` shows the same `ticketsAvailable` as just
before the job ran (FR-406).

## 2. A payment with an unknown outcome is settled by the job (US1-2, US1-3, FR-402)

```bash
O2=$(place $ADA); pay $ADA $O2 tok_sandbox_slow        # 503 payment-unavailable, charge exists at the provider
audit "select kind, outcome from payments where order_id='$O2'"     # charge | unknown
sleep 40                                                # stale after 15 s, then the next run
audit "select status from orders where id='$O2'"; audit "select count(*) from tickets where order_id='$O2'"
```

Expected: `unknown` first, then `paid` with 1 ticket, and `order.paid` in the audit trail, without any
request to the order. Repeat with `tok_sandbox_unavailable`: the lookup finds no charge, the attempt
becomes `failed` (`no charge`) and the order `expired` once its grace ends.

## 3. Provider unreachable leaves the order alone (US1-6)

Stop the simulated provider's answers by using `tok_sandbox_unavailable`, then in the same run window
make lookups fail (set `Payments__Provider=Http` with an unreachable `Payments__BaseUrl`, restart). The
log shows `JobItemSkipped … provider-unreachable`, no `ALERT`, and the order's status in the table is
unchanged. Restore the provider: the next run settles it.

## 4. The purge removes only finished, expired records (US2)

```bash
audit "select state, expires_at < now() as over from idempotency_records order by created_at"
```

With `Idempotency__RetentionHours=1` and a restart, after an hour every `completed` row with `over = t` is
gone within one purge interval, and in-progress rows are untouched. The log line is
`IdempotencyPurged deleted=N`; `grep -c response_body` over the log is 0. A repeated request with a purged
key is processed as a new request.

## 5. Two copies, one run (US3-1, SC-403)

Start a second copy on another port (`ASPNETCORE_URLS=http://localhost:5081`, same database). Watch both
logs for a minute: for each job, only one copy writes `JobRunCompleted` per interval.

```bash
audit "select name, holder_id, next_due_at, last_result, consecutive_failures from job_leases"
```

Stop the copy that holds a job with Ctrl+C: it ends within 30 s and logs `aborted`; the other copy runs the
job at its next poll without waiting for the lease to lapse.

## 6. A failing item does not stop the others (US3-2, SC-408)

A poison order cannot be made by hand through the API, so this is covered by `PoisonItemTests` (run in
section 9). It shows: a poison order's row in `job_item_failures` goes to `consecutive_failures` 1, 2, 3 …
with a growing `next_attempt_at`; the healthy orders are settled in the same runs, also with a batch size
of 1; and at the 5th failure the log has `ALERT job-item-failing` with the order and tenant IDs only.

## 7. Settings (US4-1, US4-2)

| Start with | Expected |
|---|---|
| `Jobs__PaymentSettlement__Enabled=false` | log: job off, once; no `payment-settlement` runs; the other jobs run; `GET /health/ready` is 200 |
| `Jobs__Enabled=false` | no job lines at all; the API serves requests |
| `Jobs__OrderExpiry__IntervalSeconds=1` | start fails: `Jobs:OrderExpiry:IntervalSeconds must be between 5 and 86400.` |
| `Jobs__LeaseSeconds=20` | start fails naming `Jobs:LeaseSeconds` and the required minimum |

## 8. Shutdown (US3-4, US3-5, SC-407)

Place five orders, set a slow provider delay (`Payments__SimulatedSlowDelayMilliseconds=8000`) and use
`tok_sandbox_slow` so a settlement item is in flight, then press Ctrl+C. The process exits within 30 s, the
log has `JobRunCompleted … aborted=true`, and after a restart the next run settles the order with the same
result as an uninterrupted run (`job_leases.last_result = aborted`, then `success`).

## 9. Automated checks

```bash
dotnet test tests/Acme.Ticketing.IntegrationTests -c Release --filter "FullyQualifiedName~Jobs"
dotnet test tests/Acme.Ticketing.IntegrationTests -c Release --filter "Category=Performance&FullyQualifiedName~Jobs"   # SC-406, local only
dotnet test -c Release --filter "Category!=Performance" --collect:"XPlat Code Coverage" --results-directory TestResults
```

Expected: all pass; coverage on Domain + Application stays ≥ 80 %; the compliance report lists `INT-01`
as Pass with these tests.
