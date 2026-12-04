# Contract: Order settlement and purge (what the jobs do to data)

**Feature**: 005 | **Requirements**: FR-401–FR-409, FR-411 | **Research**: R70–R72, R76

There is no HTTP contract in this feature. This is the contract between the jobs and the data: which rows
they find, what they call, and what must be true afterwards. Rules live in feature 004's `Order` and in
`OrderSettlement` (extracted from `OrderService`, behaviour unchanged).

## Discovery (read-only, ids only)

Run in a scope with **no tenant** and no transaction. The `Tenant` named filter is ignored on purpose
(`IgnoreQueryFilters([TicketingDbContext.TenantFilter])`), the soft-delete filter is kept, and only
`(tenant_id, id)` is selected.

| Job | Qualifies |
|---|---|
| `order-expiry` | `orders.status = 'awaiting_payment'` AND `hold_expires_at <= now − skew` AND (`payment_grace_ends_at IS NULL` OR `<= now − skew`) AND no `payments` row with `kind = 'charge'` and `outcome IN ('pending','unknown')` |
| `payment-settlement` | an order with a `payments` row where `outcome = 'unknown'` OR (`outcome = 'pending'` AND `attempted_at < now − Orders:StalePaymentSeconds`); any order status |

Both: join `job_item_failures` (`job_name`, `item_id`); exclude rows with `next_attempt_at > now`; order
`(failure row exists) ASC`, oldest `COALESCE(payment_grace_ends_at, hold_expires_at)` (expiry) or
`attempted_at` (settlement) ASC, `id` ASC; `LIMIT BatchSize`.

## Handling (per item, in the order's own tenant scope)

| Step | Call | Guarantee |
|---|---|---|
| scope | `TenantContext.Use(tenantId)`; `CurrentUser` = `system`; correlation = run | every query is filtered to that organizer; audit record has that tenant and the `system` actor (FR-407, FR-411) |
| expiry | `IOrderSettlement.ExpireAsync(orderId, now − skew)` | order `FOR UPDATE` → `ExpireIfDue` → one save with `order.expired` (old status → `expired`) |
| settlement | `IOrderSettlement.ResolvePendingPaymentAsync(orderId, null)` | exactly the request-path code: lookup by `ProviderKey`, apply, send new reversals, `ExpireIfDue` |

After handling, availability, listings, payment and ticket counts are unchanged by an expiry (FR-406):
an expired-by-time order was already effectively `expired`, so the counts read the same before and after
(test: counts compared around the job).

## Postconditions the tests assert

- No order is expired before `hold_expires_at` and `payment_grace_ends_at` (with the skew tolerance).
- No order with a charge in flight is expired by the expiry job.
- A provider outage leaves every order unchanged and none is marked paid or expired because of it.
- An order settled by a request first is not changed, and the job does not fail (lost race = skipped).
- At most one expiry audit record per order, at most one refund and one reversal asked of the provider per
  order, with two job hosts over the same data for 100 runs (SC-403).
- For the same scenario, job result = request result: status, tickets, audit records, provider calls
  (SC-404).
- Audit records written by a job never contain the buyer's email or name (004 rule, SC-409).

## Idempotency purge

| | |
|---|---|
| Deletes | `state = 'completed' AND expires_at <= now`; or `state = 'in_progress' AND lease_expires_at <= now − Idempotency:LeaseSeconds` |
| Keeps | completed records still within retention; in-progress records whose lease has not been over for a full extra lease; any row locked by a request at that moment (`FOR UPDATE SKIP LOCKED`) |
| Shape | chunks of 500 until `BatchSize` is reached; each chunk its own short statement; cancellation checked between chunks |
| Output | one `IdempotencyPurged` line with the count; the body, key and caller are never read or logged |
| After a purge | a repeated request with a purged key is a new request (004 `idempotency.md` retention rule) |
| Also | deletes `job_item_failures` rows not updated for 7 days |
