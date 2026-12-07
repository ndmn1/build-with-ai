# Architecture Decision Records

Significant decisions for the Acme.Ticketing backend. Each ADR records the context, the decision, the
alternatives and the consequences, and links the files that implement it. The decisions come from the
`research.md` of each feature:

| Feature | Research | IDs |
|---|---|---|
| 001 | [research.md](../../specs/001-foundation-events-crud/research.md) | `R1`–`R22` |
| 002 | [research.md](../../specs/002-tenancy-auth-audit/research.md) | `R23`–`R37` |
| 003 | [research.md](../../specs/003-venues-ticket-types/research.md) | `R38`–`R51` |
| 004 | [research.md](../../specs/004-orders-purchase/research.md) | `R52`–`R67` |
| 005 | [research.md](../../specs/005-background-workers/research.md) | `R68`–`R81` |
| 006 | [research.md](../../specs/006-check-in/research.md) | `R82`–`R96` |
| 011 | [research.md](../../specs/011-redis-cache/research.md) | `R98`–`R112` |
| 012 | [research.md](../../specs/012-messaging-notifications-realtime/research.md) | `R113`–`R140` |

Feature 007 (documentation and compliance closure) adds `R97`–`R111` in
[its research](../../specs/007-docs-compliance-closure/research.md) and no ADR, because it changes no design.

| Number | Title | Status |
|---|---|---|
| [0001](0001-clean-architecture-and-composition-roots.md) | Clean Architecture and one composition root per layer | Accepted |
| [0002](0002-controllers-over-minimal-apis.md) | Controllers over minimal APIs | Accepted |
| [0003](0003-service-per-resource-without-mediator.md) | One application service per resource, no mediator | Accepted |
| [0004](0004-body-version-optimistic-concurrency.md) | Optimistic concurrency with a version in the request body | Accepted |
| [0005](0005-named-query-filters-for-tenant-and-soft-delete.md) | Named query filters for tenant isolation and soft delete | Accepted |
| [0006](0006-database-provider-switch-and-migrations.md) | One database provider switch and EF Core migrations | Accepted |
| [0007](0007-strict-utc-timestamps.md) | Strict UTC timestamps | Accepted |
| [0008](0008-swashbuckle-with-asp-versioning.md) | Swashbuckle with Asp.Versioning for versioned API docs | Accepted |
| [0009](0009-test-stack-shouldly-archunitnet-respawn.md) | Test stack: xUnit v3, Shouldly, NSubstitute, Testcontainers, Respawn, ArchUnitNET | Accepted |
| [0010](0010-chiseled-image-and-gitleaks-cli.md) | Chiseled non-root container image and gitleaks CLI secret scan | Accepted |
| [0011](0011-jwt-bearer-from-settings-and-local-tokens.md) | JWT bearer authentication from settings, with local tokens from dotnet user-jwts | Accepted |
| [0012](0012-tenant-from-claims-permission-policies-organizers.md) | Tenant from claims, permission policies and the organizer list | Accepted |
| [0013](0013-audit-trail-interceptor-and-append-only-triggers.md) | Audit trail by SaveChanges interceptor, append-only by database triggers | Accepted |
| [0014](0014-rate-limiting-and-cors.md) | Built-in rate limiting per user or address, and an allow-list CORS policy | Accepted |
| [0015](0015-capacity-row-locks.md) | Row locks in a fixed order for the venue capacity rule | Accepted |
| [0016](0016-reference-data-and-money.md) | Reference data in code, embedded time zones, and exact prices at the currency's scale | Accepted |
| [0017](0017-idempotency-keys.md) | Idempotency keys as a middleware over a committed claim row | Accepted |
| [0018](0018-order-holds-and-availability.md) | Order holds, computed availability and the extended lock order | Accepted |
| [0019](0019-payment-gateway-and-unknown-outcomes.md) | Payment gateway, unknown outcomes and never charging twice | Accepted |
| [0020](0020-in-process-jobs-with-database-lease.md) | In-process jobs with a database lease and schedule | Accepted |
| [0021](0021-shared-settlement-and-item-backoff.md) | One settlement code path, poison-item backoff and a skew-tolerant clock | Accepted |
| [0022](0022-check-in-as-append-only-record.md) | Check-in as an append-only record, derived ticket state and a ticket lock | Accepted |
| [0023](0023-cursor-paging-and-refusal-statuses.md) | Cursor paging, refusals as 404 and 422, and lookups as POST | Accepted |
| [0024](0024-read-cache-as-service-decorators-with-scope-tokens.md) | Read cache as service decorators with scope tokens | Accepted |
| [0025](0025-failure-and-recovery-of-the-read-cache.md) | Failure and recovery of the read cache | Accepted |
| [0026](0026-domain-events-through-an-entity-raised-outbox.md) | Domain events through an entity-raised outbox | Accepted |
| [0027](0027-notifications-plan-then-dispatch-with-an-outage-safe-retry-rule.md) | Notifications: plan, then dispatch, with an outage-safe retry rule | Accepted |
| [0028](0028-live-updates-signalr-groups-by-update-kind-and-a-redis-backplane.md) | Live updates: SignalR groups by update kind and a Redis backplane | Accepted |
| [0029](0029-an-operations-tool-for-dead-events.md) | An operations tool for dead events | Accepted |

To add an ADR, copy the structure of an existing one, use the next number, and add a row here. When a
decision is replaced, set the old ADR's status to `Superseded by NNNN` instead of deleting it.
