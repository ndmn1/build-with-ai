# Quickstart: validating Orders and Ticket Purchase

**Feature**: 004-orders-purchase

This guide shows that the feature works end to end once it is implemented. The rules are in
[contracts/](contracts/) and the entities in [data-model.md](data-model.md). Commands run from
`backend/`. It assumes the setup from [002 quickstart](../002-tenancy-auth-audit/quickstart.md)
section 1 (service in Development, `$DEFAULT` and `$SECOND` organizer IDs, tokens in `$ADMIN`, `$MANAGER`, `$DOOR`, `$OTHER`) and uses
`Payments:Provider = Simulated` (the Development default), so no network provider is needed.

```bash
API=http://localhost:5080/api/v1
call() { curl -s -H "Authorization: Bearer $1" -H "Content-Type: application/json" "${@:2}"; }
key() { echo "qs-$(date +%s%N)"; }
jwt() { dotnet user-jwts create --project src/Acme.Ticketing.Api --audience acme-ticketing-api --name "$1" --role "$2" --claim tenant_id="$3" --claim "name=$4" --valid-for 8h --output token; }
ADA=$(jwt attendee-ada attendee $DEFAULT "Ada Attendee")
BOB=$(jwt attendee-bob attendee $DEFAULT "Bob Buyer")
EVE=$(jwt attendee-eve attendee $SECOND "Eve Elsewhere")      # attendee of the second organizer
```

Create a sellable event as in [003 quickstart](../003-venues-ticket-types/quickstart.md) section 2,
and keep its ID in `$E`, a 25.00 EUR ticket type with quantity 100 in `$GA`, and a free one with
quantity 10 in `$FREE`.

## 1. Seed data (FR-329)

`call $ADMIN "$API/orders?pageSize=100"` → the sample orders, at least one per status (`paid`,
`cancelled`, `expired`, `refunded`, and `awaitingPayment` or `expired` for the one placed at seed
time). Restart the service: the count doesn't change.

## 2. Ticket in 2 requests (SC-309, US1-1, US3-1)

```bash
O=$(call $ADA -X POST $API/me/orders -H "Idempotency-Key: $(key)" \
  -d "{\"eventId\":\"$E\",\"buyerName\":\"Ada Attendee\",\"buyerEmail\":\"ada@example.com\",\"lines\":[{\"ticketTypeId\":\"$GA\",\"quantity\":3}]}" | jq -r .data.id)
call $ADA -X POST $API/me/orders/$O/pay -H "Idempotency-Key: $(key)" -d '{"paymentToken":"tok_sandbox_success"}'
```

Expected: 201 with `status: awaitingPayment`, `total: 75.00`, `holdExpiresAt` 15 minutes after
`placedAt`; then 200 with `status: paid`, 3 tickets with distinct 26-character codes.
`call $MANAGER $API/events/$E/ticket-types/$GA` → `ticketsSold: 3`, `ticketsAvailable: 97`.

Free order (FR-331, 1 request): place 2 × `$FREE` → 201, `status: paid`, `holdExpiresAt: null`, 2
tickets.

## 3. Order rules (US1)

| Request (as `$ADA`) | Expected |
|---|---|
| 11 tickets on one line, or `quantity: 0`, or `$GA` on two lines | 400 listing each problem |
| `quantity` above what remains | 400 `not-enough-tickets` with `shortages[0].available`; availability unchanged |
| Lines for `$GA` and a sold-out type | 400 for the whole order; nothing held for `$GA` |
| A ticket type whose sales period ended, or an event that has ended | 400 "not on sale" |
| Cancel an order awaiting payment | 200 `cancelled`; `ticketsAvailable` back up at once |
| Cancel it again, or cancel a paid order | 400 "Only orders awaiting payment can be cancelled." |

Hold expiry (US1-6): place an order, then restart the service with `Orders__HoldMinutes=1` or wait
15 minutes → `GET` shows `status: expired`, and the ticket type's `ticketsHeld` no longer counts it.
Paying it → 400 "cannot be paid".

## 4. Idempotency (US2, SC-302)

| Step | Expected |
|---|---|
| Place with `Idempotency-Key: K1`, then send the identical request with `K1` | Second response identical (same order ID, 201, header `Idempotency-Replayed: true`); one order in `GET /me/orders` |
| Same `K1`, different `quantity` | 422 `idempotency-key-reused` |
| Two identical requests with `K2` at the same moment (`&` in the shell) | one 201, one 409 `idempotency-key-in-use`; one order |
| No header, or a 101-character key | 400 `errors["Idempotency-Key"]` |
| `$BOB` sends `K1` with his own body | processed as new |
| Place 3 when 2 remain with `K3`; free up tickets; repeat `K3` | the same 400 `not-enough-tickets` again |
| Pay with `K4` (success), repeat with `K4` | stored 200 returned; the admin view shows one `succeeded` charge |

## 5. Payment outcomes (US3)

| Token | Expected |
|---|---|
| `tok_sandbox_decline_insufficient_funds` | 402 `payment-declined`, `declineReason: "Insufficient funds."`; order still `awaitingPayment`, same `holdExpiresAt` |
| the same, 5 times with new keys, then a 6th | 6th → 400 "had 5 declined payments" |
| `tok_sandbox_invalid` | 400 `errors.paymentToken`; no charge |
| `tok_sandbox_unavailable` | 503 `payment-unavailable`; order not paid. Retry with the **same** key and `tok_sandbox_success` → 200 `paid` |
| `tok_sandbox_slow` | 503; `GET /me/orders/$O` → `paid` (the lookup found the charge); the admin view shows exactly one `succeeded` charge |
| Pay a cancelled, expired or paid order | 400 "cannot be paid" |

No card data (US3-6, SC-304): `docker compose exec postgres psql -U acme -d acme_ticketing -c "select * from payments"`
shows only references, amounts, currencies, outcomes and reasons; `grep -r tok_sandbox` in the
service log output finds nothing.

## 6. Views and isolation (US4, US5-1, US5-6, SC-305)

| Request | Expected |
|---|---|
| `call $ADA $API/me/orders` | only Ada's orders, newest first, with `meta` paging |
| `call $BOB $API/me/orders/$O` | 404 |
| `call $EVE $API/me/orders/$O` and `call $OTHER $API/orders/$O` | 404 |
| `call $MANAGER "$API/orders?eventId=$E&status=paid"` | that event's paid orders, newest first, with buyer name and email |
| `call $MANAGER "$API/orders?sortBy=buyerName"` or `?foo=1` | 400 naming the parameter |
| `call $DOOR $API/orders`, `call $ADA $API/orders`, `call $ADA $API/events` | 403 |
| `call $ADMIN -X POST $API/me/orders …` | 403 |

## 7. Refunds and rules on sold tickets (US5)

| Request | Expected |
|---|---|
| `call $ADMIN -X POST $API/orders/$O/refund -H "Idempotency-Key: R1"` | 200 `refunded`, every ticket `void`; `ticketsSold` down by 3 |
| Repeat with `R1` | stored 200 |
| Refund again with `R2` | 400 "already refunded" |
| `$MANAGER` refunds | 403 |
| Two refunds of another paid order with `R3` and `R4` at the same moment | one 200, the other 409 (or 400 if later); its `payments` show one `succeeded` refund |
| `PUT` a ticket type with sold tickets: `quantity` below sold + held, or another `currency`; `DELETE` it | 400 "tickets have been sold" |
| `DELETE $API/events/$E` while paid orders exist | 409 "The event has sold tickets" |

Audit (SC-307): `call $ADMIN "$API/audit-records?itemType=order"` → one `order.placed`,
`order.paid`, `order.cancelled`, `order.refunded` per action above (and `order.expired` with actor
`system` once an expired order was written), each with `amount`/`currency` where relevant, the
actor and the correlation ID, and no buyer email.

## 8. Rate limit (FR-324)

Send 11 place requests within a minute as `$ADA` (new keys) → the 11th is 429 with `Retry-After`;
repeating it later with the same key is processed normally (the key wasn't used).

## 9. Automated checks

```bash
dotnet build -c Release                                   # 0 warnings
dotnet test -c Release --filter "Category!=Performance"
dotnet test tests/Acme.Ticketing.IntegrationTests -c Release --filter "FullyQualifiedName~PurchaseConcurrencyTests"   # SC-301
dotnet test tests/Acme.Ticketing.IntegrationTests -c Release --filter "FullyQualifiedName~HttpPaymentGatewayTests"    # INT-03
dotnet test tests/Acme.Ticketing.IntegrationTests -c Release --filter "Category=Performance"                          # SC-308, local only
dotnet ef migrations has-pending-model-changes --project src/Acme.Ticketing.Infrastructure --startup-project src/Acme.Ticketing.Api
```

Expected: all pass; coverage on Domain + Application ≥ 80 %; no pending model changes.
