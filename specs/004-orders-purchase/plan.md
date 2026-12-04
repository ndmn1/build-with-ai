# Implementation Plan: Orders and Ticket Purchase

**Branch**: `004-orders-purchase` | **Date**: 2026-12-03 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `specs/004-orders-purchase/spec.md`

## Summary

Attendees (new role `attendee`, same identity provider, tenant from the token) place orders for one
event under `/api/v1/me/orders`, pay them through a sandbox payment provider, cancel them and see
their tickets. Organizer users list and open orders under `/api/v1/orders`, and administrators
refund paid orders in full. `Order` is a new aggregate (lines, payment attempts, tickets) that owns
every status rule (research R54). Holds are evaluated from time, not by a timer: an order awaiting
payment whose hold and payment grace period have ended is `expired` everywhere at once.

"Never oversell" works the way 003's capacity rule does (research R40), with one step added to the
lock order. A purchase takes the event `FOR SHARE`, then the ordered ticket types `FOR UPDATE` in ID
order, and then computes sold + held from order rows in one grouped query (R55). Only placing an
order increases sold + held, so paying, cancelling, expiring and refunding take no ticket type lock.

Place, pay and refund need an `Idempotency-Key`. An Api middleware claims the key in a committed
row, stores the final response (refusals included), replays it, and answers 422 for a reused key
with a different body and 409 while the first request is still running (R57). This completes
`API-10`.

Payments go through an Application `IPaymentGateway`. Its implementations are a typed `HttpClient`
for a provider-neutral sandbox contract, with Microsoft's standard resilience handler (timeout, GET
retries, circuit breaker), which completes `INT-03`, and an in-memory simulated provider for
Development and tests (R58). A payment commits "started" before the provider is called, and the
attempt ID is the provider's idempotency key. While the outcome is unknown, the tickets stay held
for a grace period, and the next access resolves the outcome with a lookup by key, so no order is
ever charged twice (R59). Refunds use the same three steps (R60). Audit records `order.placed`,
`order.paid`, `order.cancelled`, `order.expired`, `order.refunded` and `order.charge-reversed` come
from the existing interceptor through domain-raised audit entries, in the same transaction (R64).
Decisions and alternatives: [research.md](research.md) (R52–R67).

## Technical Context

**Language/Version**: C# 14 / .NET 10 (LTS), SDK pinned in `global.json` (unchanged)

**Primary Dependencies**: as in 003, plus **Microsoft.Extensions.Http.Resilience** 10.x
(Infrastructure only, with its Polly dependency) for the payment client's timeout, retry and circuit
breaker (`INT-03`, research R58). The lock files are updated on purpose for it. No other new
packages. The fake payment server in tests is a minimal ASP.NET Core app, already available
through `Microsoft.AspNetCore.Mvc.Testing`.

**Storage**: PostgreSQL 18 via EF Core 10. One additive migration `AddOrdersAndPayments` with the
new tables `orders` (soft delete), `order_lines`, `payments`, `tickets` (globally unique `code`) and
`idempotency_records`, plus their check constraints, unique indexes and the indexes for lists and
availability (data-model.md). Existing tables don't change. Row locks (`FOR SHARE` / `FOR UPDATE`)
and the idempotency claim (`INSERT … ON CONFLICT DO NOTHING`) are raw SQL in Infrastructure.

**Testing**: xUnit v3, NSubstitute, Shouldly, Testcontainers.PostgreSql, Respawn, ArchUnitNET,
`FakeTimeProvider` (unchanged). The new tests are listed in research R67. The new concurrency
tests are `PurchaseConcurrencyTests` (SC-301: 200 × 50, repeated 50 times),
`IdempotencyTests.ConcurrentDuplicate` and `RefundConcurrencyTests`. `HttpPaymentGatewayTests`
runs against a fake HTTP server (`INT-03` How to verify), `SensitiveDataScanTests` covers SC-304,
and `OrdersPerformanceTests` covers SC-308. The authorization matrix covers the 8 new operations
and the attendee role on every existing operation.

**Target Platform**: Linux container (chiseled, non-root), unchanged. Outbound HTTPS to the
payment provider's sandbox when `Payments:Provider = Http`.

**Project Type**: Web service (REST API), single backend solution

**Performance Goals**: SC-308: p95 < 1 s for placement (provider time excluded), order list and
order get, with 10 000 orders for one organizer, on a developer machine
(`Category=Performance`). Each purchase holds its locks for one short transaction. No transaction
is open during a provider call.

**Constraints**: 0 build warnings. The tenant comes only from the token, and the attendee only from
`sub`. A lost purchase race returns the "not enough tickets" 400, never 409 or 500. No order is
charged or refunded twice. No card data, no payment token and no buyer email in logs or audit
records. `Payments:TimeoutSeconds` < `RequestLimits:TimeoutSeconds`, and `Idempotency:LeaseSeconds` >
`RequestLimits:TimeoutSeconds` + 2 × `Payments:TimeoutSeconds`. A request makes at most two
provider calls (a lookup, then a charge, refund or reversal).
Existing responses only gain fields (`ticketsSold`, `ticketsHeld`, `ticketsAvailable`). The
migration is additive.

**Scale/Scope**: 8 new endpoints (5 attendee, 3 organizer), 4 new entities plus the idempotency
record, 1 new role, 3 new permissions, 1 named rate limit policy, 4 new option sections, 1
migration and 3 ADRs. Two checklist items move to Pass: `API-10` and `INT-03`. The 422 shape of
`API-06` is also completed.

No `NEEDS CLARIFICATION` remains. All open choices are resolved in [research.md](research.md).

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Principle | How this plan complies | Status |
|---|---|---|
| **I. Clean Architecture & One Composition Root** | `Order`, `OrderLine`, `Payment`, `Ticket`, `NotEnoughTicketsException`, `IRecordsAuditEvents` and the status rules are plain C# in Domain. `IOrderService`, `IOrderAdminService`, their models, Mapperly mappers, `IOrderRepository`, `IIdempotencyStore`, `IPaymentGateway`, `ITicketCodeGenerator` and the options are in Application. EF configurations, repositories with lock SQL, `EfIdempotencyStore`, `HttpPaymentGateway` (with the resilience package), `SimulatedPaymentGateway`, the code generator, the migration and the seed data are in Infrastructure. Controllers, request DTOs, validators, `IdempotencyMiddleware` and the `purchase` rate-limit policy are in Api. Registrations go only through `AddApplication()` / `AddInfrastructure()` / `AddApi()`, and the middleware is added inside `UseApi()`, so `Program.cs` is unchanged (`CB-03`). Commands become entities only through `Order.Place` and the order's behaviour methods (`A03`). Responses are dedicated records with no `TenantId` and no entity (`API-08`). The ArchUnitNET rules gain one: Polly and `Microsoft.Extensions.Http.Resilience` only in Infrastructure (`TST-05`). | ✅ |
| **II. Tenant Isolation (NON-NEGOTIABLE)** | `Order`, `OrderLine`, `Payment`, `Ticket` and the idempotency record are `ITenantOwned`, so the named `Tenant` filter and tenant stamping apply. Attendee operations also filter on `AttendeeId == sub`. Another attendee's or organizer's order → 404. The raw lock and claim SQL names `tenant_id` explicitly (Complexity Tracking, as in 003). Idempotency keys are scoped to `(tenant, caller)`. Provider calls carry the order ID as their reference, and no outbound data mixes tenants. The globally unique ticket `code` index is a uniqueness constraint only: lookups by code still go through the tenant filter. `TST-04`: the auto-enumerating matrix covers 401/403/404 for the 8 operations, and `TenantIsolationTests` covers SC-305 with two organizers and two attendees. | ✅ |
| **III. Secure by Default** | Every new action has `[Authorize(Policy = …)]` with `orders:buy`, `orders:read` or `orders:refund`. The policies are generated from `Permissions.All` with the active-organizer requirement (`SEC-01`, `SEC-02`). The role table changes only in `RolePermissions`. `Payments:ApiKey` is a secret: user secrets or `.env` locally and AWS Secrets Manager when deployed. It is never in `appsettings*.json`, and gitleaks covers it (`SEC-04`, `CB-05`). `buyerName`, `buyerEmail` and `paymentToken` are masked, and bodies are still not logged (`SEC-05`, R66). The service never receives card data (tokens only), and payments go only to the provider's sandbox (`SEC02`). The new package goes through the `SEC-08` scan. The `purchase` limit is added on top of the global limit, with 429 + `Retry-After` (`API-11`). CORS and `no-store` are unchanged (`API-12`, `API-13`). | ✅ |
| **IV. Audit Trail & Data Integrity** | Order actions write audit records in the same save through the existing interceptor (R64). Refunds, a constitution-required audited action, show the amount, actor and correlation ID (`SEC-07`). New entities derive from `Entity`: UUID v7, stamps, version (`D04`, `D06`, `D07`). Orders are soft-deleted, with no delete endpoint, and lines, payments and tickets are never removed (`D05`, FR-326). PKs, FKs (`SET NULL` for order line → ticket type, R56), unique indexes (request key, ticket code, idempotency key), check constraints and max lengths are in mappings and the migration. Violations → 409 (`DAT-05`). A stale concurrent save → 409 (`DAT-04`). `IOrderRepository` extends `IRepository<T>`. Writes use `ExecuteInTransactionAsync` (`DAT-01`). The migration is additive and not auto-applied in Production (`DAT-03`). Seed data is idempotent and only for Development and Testing (`DAT-06`). | ✅ |
| **V. Uniform API Contract** | Kebab-case plural resources, with `me/orders` as the attendee scope and `pay`, `cancel` and `refund` as explicit non-CRUD actions (`API-02`, `API-14`, R53). Place → 201 + `Location`. The actions → 200 with the order (`API-15`). The envelope comes from the existing filter (`API-05`). Errors are ProblemDetails from the central handler, which gains `NotEnoughTicketsException` → 400 with `shortages`, 402 `payment-declined`, 502 `refund-declined` and 503 `payment-unavailable` with `Retry-After`. The idempotency middleware hands exceptions to that same handler and adds 422 and 409 ProblemDetails (`API-06`, `API-07`). Every request uses FluentValidation, with the rules repeated in Domain (`API-04`). Offset paging 20/100, allow-listed filters and sorts, ID tie-break and unknown → 400 (`API-09`). Idempotency follows `API-10` exactly: replay, 422, concurrent 409 and 24 h retention. OpenAPI documents the `Idempotency-Key` header and the new error responses (`API-03`). | ✅ |
| **VI. Observable & Resilient Operations** | Logging only through `ILogger<T>` source-generated messages, with no token, card data or email (`OBS-01`). The correlation ID is forwarded to the provider by the existing `CorrelationIdDelegatingHandler` (`OBS-02`). Provider calls get HttpClient spans and the lock SQL gets Npgsql spans (`OBS-05`). Every async method forwards `CancellationToken`, and CA2016 stays an error. The provider call uses its own timeout, so client disconnects and shutdown don't leave a payment half-recorded (step 1 is committed and step 3 resolves it) (`OBS-06`). `INT-03`: typed client behind `IPaymentGateway`, base URL and key from validated options, total and per-attempt timeouts, retry only for GET, circuit breaker, provider errors mapped to application outcomes, and a simulated provider plus a fake server for tests. No background worker is added (`INT-01` is feature 005). Readiness includes a `payment-provider` check (`OBS-04`). It reports `Degraded`, never `Unhealthy`, while the payment client's circuit is open, and it makes no call to the provider, so an outage there shows up in readiness but doesn't take the API out of rotation. | ✅ |
| **VII. Verified Quality & Delivery** | New typed options `Orders`, `Idempotency`, `Payments` and `RateLimiting:Purchase`, validated at startup, with cross-option checks on the timeout order and `Simulated` refused outside Development and Testing (`CB-04`). The package is in `Directory.Packages.props` and the lock files are regenerated on purpose (`CB-08`). Format and 0 warnings (`CB-06`, `CB-07`). Unit tests for the aggregate and services keep Domain + Application coverage ≥ 80 % (`TST-01`, `TST-02`). Integration tests on Testcontainers cover every endpoint, the migration, concurrency and the error format (`TST-03`). README, `docs/architecture.md` and ADRs 0017–0019 are updated (`DEL-05`), and so is the compliance report: `API-10` and `INT-03` → Pass (`OPS-04`). `.env.example` documents `Payments__ApiKey` (`DEL-01`, `CB-05`). | ✅ |
| **VIII. Frontend Apps** | N/A: backend-only feature. The `/me/orders` contract, the ticket codes and the `Idempotency-Key` behaviour are what the 009 storefront and the 010 check-in app will use through the generated client. | N/A |
| **Stack table** | Every choice comes from the Effective Answers: modules Orders and Tickets (`A02`), idempotency keys and rate limiting (`API07.IDEM`, `API07.RATE`), sample HTTP client integration (`B03`), EF Core + PostgreSQL + migrations (`D01`–`D03`), UUID v7, soft delete for orders, stamps and concurrency (`D04`–`D07`), permission policies (`I02`), shared DB + `TenantId` (`I04`), financial data with no card data (`SEC02`), audit (`SEC04`). Microsoft.Extensions.Http.Resilience is the `INT-03` example's own handler and replaces no Effective Answer. No named payment provider is chosen, because `B03` doesn't name one. | ✅ |
| **Phase 2 / 3 deferrals** | No queue (`INT-02`): payment and refund outcomes are resolved on access now. Feature 005's worker and a later queue consumer would call the same `ResolvePendingPaymentAsync` application method. No cache (`INT-04`): availability is read through `IOrderRepository.GetTicketCountsAsync`, the seam for a cached decorator with tenant-scoped keys, and `IIdempotencyStore` is the seam for a Redis store. No notifications (`INT-06`): order paid and refunded are the points where an `IOrderNotifier` would be called later. No real-time availability (`INT-07`). No client credentials (`SEC-03`): the provider uses an API key per configuration. | ✅ |

**Gate result (pre-research)**: PASS against constitution v1.1.1. The 002 entry (externally
assigned `Organizer.Id`) and the 003 entry (raw row-lock SQL outside the EF tenant filter) are
carried forward. The 003 entry is extended to the new lock and claim SQL below.

**Gate result (post-design re-check)**: PASS with the justified deviation below.
[data-model.md](data-model.md) keeps `TenantId` out of every request and response.
[contracts/](contracts/) give every new operation its permission, its idempotency behaviour and its
400/402/404/409/422/502/503 outcomes. The catalog delta is additive, plus three refusals that
FR-321 requires. Two decisions that first went beyond the spec's wording were accepted on
2026-12-03 and added to the spec (FR-311, FR-314, FR-321, FR-325): the automatic reversal of a
charge that is confirmed only after the order expired (R59), and refusing event deletion while a
payment is in flight, after which awaiting orders of a deleted event can't be paid (R62).

## Checklist items exercised by this feature

| Area | Items | Evidence added | Status change |
|---|---|---|---|
| API | API-10 | Idempotency middleware and store; replay, 422, concurrent 409, retention and cross-caller tests | Pending → **Pass** |
| Integration | INT-03 | `IPaymentGateway`, typed client with resilience handler, simulated provider; fake-server tests for success, error, timeout and circuit breaker | Pending → **Pass** |
| API | API-01, API-04, API-05, API-06, API-07, API-09, API-11, API-14, API-15 | Orders follow the events pattern; validators; envelope; 402/422/502/503 ProblemDetails (422 shape of API-06 completed); paging, filters and sorts; `purchase` rate limit; `me` scope and actions | evidence |
| Data | DAT-01, DAT-04, DAT-05, DAT-06 | Order repository and transactions; constraints → 409; seed orders | evidence |
| Security | SEC-02, SEC-05, SEC-06, SEC-07 | 3 permissions and the attendee role; masking of buyer fields and token; tenant- and attendee-scoped orders and keys; refund audit | evidence |
| Testing | TST-03, TST-04, TST-05 | New integration tests; matrix covers 8 operations and the attendee role; resilience package confined to Infrastructure | evidence |
| Delivery / Ops | CB-04, DEL-05, OPS-04 | New validated options; ADRs 0017–0019, README, architecture doc, report | evidence |

## Project Structure

### Documentation (this feature)

```text
specs/004-orders-purchase/
├── spec.md
├── plan.md                        # This file
├── research.md                    # Phase 0 decisions (R52–R67)
├── data-model.md                  # Order aggregate, lines, payments, tickets, idempotency record, options, seed data
├── quickstart.md                  # Validation guide
├── contracts/
│   ├── my-orders-api.md           # /api/v1/me/orders (attendee)
│   ├── orders-api.md              # /api/v1/orders (organizer)
│   ├── idempotency.md             # Idempotency-Key semantics (API-10)
│   ├── payment-provider.md        # Outbound sandbox provider contract and test tokens (INT-03)
│   ├── catalog-changes.md         # Ticket type availability fields; FR-321 refusals; event delete
│   └── permissions-and-audit.md   # Role table, purchase rate limit, order audit actions
├── checklists/
│   └── requirements.md
└── tasks.md                       # Phase 2 (/speckit-tasks; not created here)
```

### Source Code (repository root)

> **Layout:** paths are relative to `backend/` unless they start with `docs/` or `specs/`.
> New files are marked `+` and changed files `~`.

```text
Directory.Packages.props                         ~ Microsoft.Extensions.Http.Resilience
src/
├── Acme.Ticketing.Domain/
│   ├── Common/IRecordsAuditEvents.cs            + PendingAuditEntry(verb, changes, bySystem) drained by the interceptor
│   ├── Orders/Order.cs                          + aggregate: Place, StartPayment, CompletePayment, Decline/Reject/MarkPaymentUnknown, RestartPayment, ReverseLateCharge, CompleteReversal, FailReversal, Cancel, Expire, StartRefund, MarkRefundUnknown, RestartRefund, CompleteRefund, FailRefund, EffectiveStatus
│   ├── Orders/OrderLine.cs, Payment.cs, Ticket.cs  +
│   ├── Orders/OrderStatus.cs, PaymentKind.cs, PaymentOutcome.cs, TicketStatus.cs  +
│   ├── Orders/NotEnoughTicketsException.cs      + DomainValidationException with shortages
│   ├── Orders/TicketCounts.cs                   + sold / held per ticket type (input to Place and FR-321 checks)
│   └── Events/Event.cs                          ~ UpdateTicketType / RemoveTicketType take soldOrHeld (FR-321)
├── Acme.Ticketing.Application/
│   ├── Abstractions/IIdempotencyStore.cs        +
│   ├── Abstractions/IPaymentGateway.cs          + ChargeRequest, RefundRequest, GatewayResult, PaymentProviderUnavailableException
│   ├── Abstractions/ITicketCodeGenerator.cs     +
│   ├── Identity/Roles.cs                        ~ attendee
│   ├── Identity/Permissions.cs                  ~ orders:buy, orders:read, orders:refund
│   ├── Identity/RolePermissions.cs              ~ FR-322 columns
│   ├── Orders/IOrderRepository.cs               +
│   ├── Orders/OrderService.cs                   + place, list/get own, pay (3 steps), cancel, ResolvePendingPaymentAsync
│   ├── Orders/OrderAdminService.cs              + list/get, refund (3 steps)
│   ├── Orders/OrderModels.cs, ListOrdersQuery.cs, OrderMapper.cs  +
│   ├── Orders/OrdersOptions.cs, IdempotencyOptions.cs  + validated options
│   ├── TicketTypes/ITicketTypeRepository.cs     ~ LockAsync(ids)
│   ├── TicketTypes/TicketTypeService.cs, TicketTypeModels.cs, TicketTypeMapper.cs  ~ counts in responses; soldOrHeld into Event methods
│   ├── Events/IEventRepository.cs               ~ LockAsync(id, shared)
│   ├── Events/EventService.cs                   ~ delete under lock; 409 when sold tickets or payments in flight
│   └── DependencyInjection.cs                   ~ services, options
├── Acme.Ticketing.Infrastructure/
│   ├── Persistence/
│   │   ├── Configurations/OrderConfiguration.cs, OrderLineConfiguration.cs, PaymentConfiguration.cs, TicketConfiguration.cs, IdempotencyRecordConfiguration.cs  +
│   │   ├── Repositories/OrderRepository.cs              + LockAsync, effective-status SQL, GetTicketCountsAsync, SearchAsync
│   │   ├── Repositories/TicketTypeRepository.cs         ~ LockAsync(ids)
│   │   ├── Repositories/EventRepository.cs              ~ FOR SHARE mode
│   │   ├── Interceptors/AuditTrailInterceptor.cs        ~ drains IRecordsAuditEvents entries
│   │   ├── Migrations/<ts>_AddOrdersAndPayments.cs      +
│   │   ├── Seeding/DevDataSeeder.cs                     ~ attendees' orders in each status
│   │   └── TicketingDbContext.cs                        ~ DbSets
│   ├── Idempotency/IdempotencyRecord.cs, EfIdempotencyStore.cs  + record; claim (ON CONFLICT), complete, release, takeover
│   ├── Payments/PaymentsOptions.cs              + validated; Simulated only in Development/Testing
│   ├── Payments/PaymentProviderHealthCheck.cs   + readiness: Degraded while the circuit is open (OBS-04)
│   ├── Payments/HttpPaymentGateway.cs           + typed client (contracts/payment-provider.md)
│   ├── Payments/SimulatedPaymentGateway.cs      + in-memory sandbox with test tokens
│   ├── Payments/PaymentsServiceCollectionExtensions.cs  + AddHttpClient + AddResilienceHandler (timeout, GET-only retry, circuit breaker)
│   ├── Tickets/RandomTicketCodeGenerator.cs     + 128-bit Crockford Base32
│   └── DependencyInjection.cs                   ~ repositories, store, gateway, generator
└── Acme.Ticketing.Api/
    ├── Controllers/V1/MyOrdersController.cs     + /api/v1/me/orders (+ /pay, /cancel)
    ├── Controllers/V1/OrdersController.cs       + /api/v1/orders (+ /refund)
    ├── Contracts/Orders/*.cs                    + PlaceOrderRequest, PayOrderRequest, ListMyOrdersRequest, ListOrdersRequest + validators
    ├── Mapping/OrdersApiMapper.cs               +
    ├── Idempotency/IdempotentAttribute.cs       + endpoint metadata
    ├── Idempotency/IdempotencyMiddleware.cs     + header check, fingerprint, claim, buffer, complete/release, replay
    ├── Infrastructure/GlobalExceptionHandler.cs ~ NotEnoughTickets → 400 + shortages; PaymentDeclined → 402; RefundDeclined → 502; PaymentUnavailable → 503 + Retry-After
    ├── Security/RateLimitingOptions.cs, RateLimitingSetup.cs  ~ "purchase" policy
    ├── Observability/SensitiveDataMasking.cs, Options/LoggingMaskOptions.cs  ~ buyerName, buyerEmail, paymentToken
    ├── OpenApi/IdempotencyKeyOperationFilter.cs + header parameter + 409/422 responses on [Idempotent] operations
    ├── DependencyInjection.cs                   ~ middleware after UseAuthorization
    └── Acme.Ticketing.Api.http                  ~ order, pay, cancel, refund requests

tests/
├── Acme.Ticketing.UnitTests/
│   ├── Domain/Orders/OrderPlaceTests.cs, OrderPaymentTests.cs, OrderCancelExpireTests.cs, OrderRefundTests.cs, OrderEffectiveStatusTests.cs  +
│   ├── Domain/Events/EventTicketTypeTests.cs               ~ FR-321 soldOrHeld rules
│   ├── Application/Orders/OrderService*Tests.cs, OrderAdminService*Tests.cs  + (NSubstitute gateway and repositories)
│   └── Application/Identity/RolePermissionsTests.cs        ~ attendee and order permissions
├── Acme.Ticketing.IntegrationTests/
│   ├── Orders/PlaceOrderTests.cs, GetMyOrderTests.cs, ListMyOrdersTests.cs, PayOrderTests.cs, CancelOrderTests.cs  + US1, US3, US4
│   ├── Orders/ListOrdersAdminTests.cs, GetOrderAdminTests.cs, RefundOrderAdminTests.cs  + US5
│   ├── Tickets/RandomTicketCodeGeneratorTests.cs           + format, uniqueness sample (UnitTests reference only Domain and Application)
│   ├── Idempotency/EfIdempotencyStoreTests.cs              + claim, takeover, release
│   ├── Payments/SimulatedPaymentGatewayTests.cs            + sandbox tokens, same key → one charge
│   ├── Orders/PurchaseConcurrencyTests.cs                  + SC-301
│   ├── Orders/HoldExpiryTests.cs                           + FakeTimeProvider: expiry, grace period, late confirmation
│   ├── Orders/PaymentFlowTests.cs                          + decline limit, invalid token, slow, unavailable, same-key retry → one charge
│   ├── Orders/RefundConcurrencyTests.cs                    + US5-7
│   ├── Idempotency/IdempotencyTests.cs                     + replay, refusal replay, 422, concurrent 409, cross-caller, retention, 401/403/429 don't use keys
│   ├── Payments/HttpPaymentGatewayTests.cs                 + INT-03 against FakePaymentProviderServer
│   ├── Payments/FakePaymentProviderServer.cs               + minimal Kestrel app on a random port
│   ├── TicketTypes/TicketTypeSoldRulesTests.cs             + FR-321, availability fields
│   ├── Events/EventDeleteWithOrdersTests.cs                + 409
│   ├── Security/AuthorizationMatrixTests.cs                ~ expected permission per new route; attendee on every route
│   ├── Security/RolePermissionTests.cs, TenantIsolationTests.cs  ~ SC-305
│   ├── Security/SensitiveDataScanTests.cs                  + SC-304
│   ├── Security/RateLimitingTests.cs                       ~ purchase policy
│   ├── Audit/AuditTrailTests.cs                            ~ order actions, system actor, no email
│   ├── Persistence/MigrationTests.cs, DevDataSeederTests.cs  ~
│   ├── OpenApi/OrdersOpenApiTests.cs                       + Idempotency-Key header, error responses
│   ├── Performance/OrdersPerformanceTests.cs               + SC-308
│   └── Infrastructure/ApiFactory.cs, TestTokens.cs, OrderTestHelpers.cs  ~ simulated gateway access, attendee tokens, + order helpers
└── Acme.Ticketing.ArchitectureTests/LayerDependencyTests.cs  ~ Polly / Http.Resilience only in Infrastructure

docs/
├── architecture.md                          ~ Orders module, lock order, payment sequence diagram
├── adr/0017-idempotency-keys.md             +
├── adr/0018-order-holds-and-availability.md +
├── adr/0019-payment-gateway-and-unknown-outcomes.md  +
└── compliance-report.md                     ~ API-10, INT-03 → Pass; evidence rows
README.md                                    ~ attendee role, permissions, routes, settings, test tokens
../.env.example                              ~ Payments__ApiKey placeholder
```

**Structure Decision**: Keep the four Clean Architecture projects and three test projects. Orders,
lines, payments and tickets form one Domain folder `Orders/`, because they are one aggregate.
Payment adapters live in Infrastructure `Payments/`, and idempotency is split between an Api
middleware (HTTP concerns) and an Infrastructure store behind an Application interface.

## Key design notes

- **Lock order across features** (extends 003 R40): event (`FOR SHARE` for purchases and payment
  starts, `FOR UPDATE` for 003 writes and event delete) → venue (003) → ticket types in ID order
  (`FOR UPDATE`, purchases only) → order (`FOR UPDATE`, payment, cancel, refund). Every path takes
  locks in this order, so they can't deadlock.
- **Write paths** (each a `ExecuteInTransactionAsync` block):
  - *Place*: request-key lookup (existing order → return it) → event `FOR SHARE` → ticket types
    `FOR UPDATE` → load event + ticket types → `GetTicketCountsAsync` → `Order.Place` → save.
  - *Pay*: [txn 1] event `FOR SHARE` → order `FOR UPDATE` → resolve or expire if needed →
    `StartPayment` → save · [no txn] provider charge · [txn 2] order `FOR UPDATE` → complete,
    decline, reject or mark unknown → save.
  - *Cancel*: order `FOR UPDATE` → resolve if needed → expire-or-cancel → save.
  - *Refund*: [txn 1] order `FOR UPDATE` → resolve if needed → `StartRefund` → save · provider refund · [txn 2] order
    `FOR UPDATE` → complete or fail → save.
  - *Ticket type update/delete* (003 path): adds `GetTicketCountsAsync` inside the event lock.
  - *Event delete*: event `FOR UPDATE` → `CountBlockingEventDeleteAsync` → 409 or soft delete.
- **Expired is computed, then stored lazily**: reads (lists, filters, availability, GET) use the
  effective status in SQL. The first write to an effectively expired order stores `expired` and
  writes the `system` audit record. If that write is refused (for example a pay attempt), the
  expiry is stored in its own transaction before the 400 is returned.
- **Request timing**: `Payments:TimeoutSeconds` (10) < `RequestLimits:TimeoutSeconds` (30) <
  `Idempotency:LeaseSeconds` (120; must exceed 30 + 2 × 10 = 50), and `Payments:TimeoutSeconds` <
  `Orders:StalePaymentSeconds` (60). This is checked at startup, so a claim can't lapse while its
  request is still running, and a `pending` attempt is treated as stale (and resolved by lookup)
  only after its provider call must have ended. A resolution sends at most one new provider call
  after its lookup; anything further waits for the next access.
- **Resolution of in-flight attempts**: `ResolvePendingPaymentAsync` resolves `unknown` and stale
  `pending` charges, refunds and automatic reversals (data-model.md "Resolution"), so a crash,
  timeout or client disconnect between step 1 and step 3 never leaves an order blocked. The
  provider call and step 3 run with a token from the application's stopping token and the
  provider timeout, not the request-abort token, so a client disconnect doesn't cut a started
  payment short.
- **Time**: hold, grace, sales period and retention use `TimeProvider`, so tests use
  `FakeTimeProvider` to cross hold and grace boundaries.

## Complexity Tracking

The 002 entry (`Organizer.Id` not UUID v7) is unchanged and not repeated. The 003 entry (raw
row-lock SQL outside the EF tenant filter) is carried forward and extended:

| Violation | Why Needed | Simpler Alternative Rejected Because |
|---|---|---|
| Raw SQL that doesn't go through the EF Core named `Tenant` query filter (constitution II): the new `FOR SHARE` event lock, the ticket type `FOR UPDATE` lock, the order `FOR UPDATE` lock (with `attendee_id` for attendee operations) and the idempotency claim `INSERT … ON CONFLICT DO NOTHING` / conditional takeover `UPDATE` | Row locks and `ON CONFLICT` can't be expressed in LINQ. Each statement names `tenant_id = @tenant` from `ITenantContext` (and `is_deleted = false` for events and orders) explicitly. No other order query is raw SQL: counts, lists and delete checks are LINQ and keep the filters. Lock statements return only existence (and IDs needed for the next lock). The tracked loads that follow go through the normal filters. `TenantIsolationTests` checks that a foreign order or ticket type ID gets 404 / 400 and takes no lock, and `IdempotencyTests` checks that the same key in two organizers is two records. | Without row locks, "never oversell" with the required error type is not possible at the SC-301 load (research R55, as R40 in 003). Without a committed claim, a concurrent duplicate would block on an uncommitted insert instead of getting 409 (R57). |
| `GET /api/v1/me/orders/{id}` and `GET /api/v1/orders/{id}` run `ResolvePendingPaymentAsync`, which can complete a payment, issue tickets or send a reversal refund to the provider (constitution V: GET is safe) | Without a background worker (feature 005), a payment with an unknown outcome is only settled when someone opens the order. The GET doesn't start any new action: it records what the provider already did, or finishes a refund the system already owes. Every provider call uses the attempt's existing `ProviderKey`, so repeating the GET has no further effect. | Leaving unknown payments unsettled until the attendee pays or cancels again would keep `unknown` showing and the tickets held until the grace end, and would leave late charges unrefunded. A separate `POST …/resolve` would make clients call it before every read. Feature 005's worker takes this over, and the GET then keeps it only as a fallback. |
| Microsoft.Extensions.Http.Resilience (and Polly, transitively) added to Infrastructure | `INT-03` requires a timeout, retries for safe calls only and a circuit breaker. This is the checklist's own example (`AddStandardResilienceHandler`), it comes from Microsoft, and the architecture tests keep it in Infrastructure. | Hand-written retry and breaker logic in a `DelegatingHandler` (more code to test and maintain, and less proven than the standard handler). |
