# Integrations

For a developer who has to add a cloud or infrastructure integration (a queue, a cache, object storage,
notifications, real-time updates). It shows where each one plugs in, what it replaces and what stays
untouched. It is the evidence for checklist item `INT-08`; the recorded package check is in the
[compliance report](compliance-report.md#evidence-runs-feature-007).

## The rule

Every integration with something outside the process is reached through an interface owned by
Application, and its provider code lives in Infrastructure. Domain and Application reference no cloud,
queue, cache or storage library. Adding a provider means adding an implementation and registering it in
`AddInfrastructure`; Domain, existing use cases and controllers do not change. The rule is the
Clean Architecture rule of [ADR 0001](adr/0001-clean-architecture-and-composition-roots.md) applied to
infrastructure; [architecture.md](architecture.md) shows the layers.

## The pattern, worked through the payment gateway

The payment provider is the one external integration that exists, so it is the model to copy
([ADR 0019](adr/0019-payment-gateway-and-unknown-outcomes.md)).

| Part | File |
|---|---|
| Interface (Application) | [IPaymentGateway.cs](../backend/src/Acme.Ticketing.Application/Abstractions/IPaymentGateway.cs) |
| Real provider (Infrastructure) | [HttpPaymentGateway.cs](../backend/src/Acme.Ticketing.Infrastructure/Payments/HttpPaymentGateway.cs) |
| Local provider, no network | [SimulatedPaymentGateway.cs](../backend/src/Acme.Ticketing.Infrastructure/Payments/SimulatedPaymentGateway.cs) |
| Settings and their startup rules | [PaymentsOptions.cs](../backend/src/Acme.Ticketing.Infrastructure/Payments/PaymentsOptions.cs) |
| Registration, timeout, retries, circuit breaker | [PaymentsServiceCollectionExtensions.cs](../backend/src/Acme.Ticketing.Infrastructure/Payments/PaymentsServiceCollectionExtensions.cs) |
| Health check | [PaymentProviderHealthCheck.cs](../backend/src/Acme.Ticketing.Infrastructure/Payments/PaymentProviderHealthCheck.cs) |
| Tests against a fake provider | [HttpPaymentGatewayTests.cs](../backend/tests/Acme.Ticketing.IntegrationTests/Payments/HttpPaymentGatewayTests.cs) with [FakePaymentProviderServer.cs](../backend/tests/Acme.Ticketing.IntegrationTests/Payments/FakePaymentProviderServer.cs) |

The steps to copy: (1) define the interface in Application in the vocabulary of the use case, not of the
vendor; (2) implement it in an Infrastructure folder named after the capability; (3) bind its settings to
typed options validated at startup, with the secret kept out of source ([secrets](operations/secrets.md));
(4) register it from `AddInfrastructure`; (5) give it a local implementation or emulator so development
and tests need no account; (6) add a readiness check and cap every call with a timeout; (7) test the
real implementation against a fake server.

## The five deferred integrations

All five are Phase 2 items and none is built. Names marked *to add (proposal)* do not exist in code; they
are suggestions that the feature adding the integration may change. Decisions are in
[configuration.md](../configuration.md) (`B02`, `B04`–`B07`; `B08` is "AWS-compatible, behind interfaces").

| Integration (checklist item) | Interface | Provider folder | Development emulator | Tenant rule |
|---|---|---|---|---|
| Queue (`INT-02`), RabbitMQ; SQS / SNS can replace it | Message publisher: *to add (proposal)* in `Application/Abstractions`. Jobs already read their work through `IJobWorkSource` | `Infrastructure/Messaging/` *(proposal)* | RabbitMQ container in Compose | A message carries the tenant and the correlation ID; a consumer sets the tenant scope per message |
| Cache (`INT-04`), memory + Redis (**built**, feature 011) | `IReadCache` in `Application/Caching`; the venue, event and ticket type services are decorated (`CachedVenueService`, `CachedEventService`, `CachedTicketTypeService`) | `Infrastructure/Caching/` | Redis container in Compose | Every key starts with the tenant ID |
| Object storage (`INT-05`), S3-compatible | File storage: *to add (proposal)* | `Infrastructure/Storage/` *(proposal)* | MinIO container in Compose | Every path starts with the tenant ID |
| Notifications (`INT-06`), email + SMS | Notification sender: *to add (proposal)*; the architecture notes name `IOrderNotifier` for orders | `Infrastructure/Notifications/` *(proposal)* | Fake providers that capture messages (no cloud account) | Recipient data is masked in logs (`Logging:Masking`); a send is tenant-scoped |
| Real-time (`INT-07`), SignalR | Real-time notifier: *to add (proposal)* | `Infrastructure/Realtime/` *(proposal)* | In-process hub | Groups are tenant-scoped |

### Queue (`INT-02`)

Order expiry, payment settlement and the idempotency purge run in-process behind `IJobWorkSource`,
`IJobLeaseStore` and `IOrderSettlement` ([ADR 0020](adr/0020-in-process-jobs-with-database-lease.md)).
A queue adds a publisher; a job can then publish one message per order instead of returning IDs, with
the job body unchanged. Per-message tenant scope uses the same `ITenantScopeFactory` the jobs use.

### Cache (`INT-04`)

Built in feature 011 as the second worked pattern after the payment gateway
([ADR 0024](adr/0024-read-cache-as-service-decorators-with-scope-tokens.md),
[ADR 0025](adr/0025-failure-and-recovery-of-the-read-cache.md)). The decorators sit over the **application
services**, not the repositories, so the cached answer is the response the API sends. Keys are
`{tenantId}:{module}:{entity}:{id}`; a write replaces the token of the scopes it affects and a read stores its
answer only if the token it read under is still current. The cache is off by default (`Cache:Enabled`); with it
off no cache code runs. The lock and change paths read the database. `StackExchange.Redis` is referenced only
from Infrastructure (`StackExchange_Redis_is_referenced_only_from_infrastructure`).

Still open seams: the rate limiter's partition key for a shared limiter, and Redis behind `IIdempotencyStore`
and `IJobLeaseStore`; a first-level in-process cache could be added behind the same port together with a
pushed invalidation (feature 012).

### Object storage (`INT-05`)

Venue and event images and ticket PDFs. `Venue` can gain an image reference without changing existing
fields; the store hides bucket names and the vendor SDK.

### Notifications (`INT-06`)

Called after a commit, from one place per event: order paid or refunded in `OrderService` and a check-in in
`CheckInService` (the single spot after the commit). Failures must not roll back the business change; a
queue (above) is the natural way to retry.

### Real-time (`INT-07`)

Live availability and check-in counters. The attendance summary is one read-only query, so a hub can push
the same values; groups are named by tenant and event.

## What stays unchanged

For each integration, adding a provider changes only Infrastructure (the provider folder and
`AddInfrastructure`) plus a new interface file in Application:

| Integration | Unchanged |
|---|---|
| Queue | Domain; the three job bodies in `Application/Jobs`; controllers |
| Cache | Domain; `EventService`, `VenueService`, `TicketTypeService`, `OrderService` (the decorators wrap them behind the same interfaces); controllers |
| Object storage | Domain entities' existing fields; existing use cases; controllers |
| Notifications | Domain; existing use case results (the call is added, no behaviour changes); controllers |
| Real-time | Domain; existing use cases; controllers (the hub is a new endpoint) |

## Checks that keep the rule true

- `Domain_assembly_references_no_package_or_other_layer` fails if Domain references any package.
- `Application_depends_only_on_domain` fails if Application references Infrastructure, Api, EF Core,
  ASP.NET Core or Npgsql.
- `Polly_and_http_resilience_are_referenced_only_from_infrastructure`, `Npgsql_is_referenced_only_from_infrastructure`
  and `NodaTime_is_referenced_only_from_infrastructure` keep those libraries in Infrastructure.
- A recorded `dotnet list package` of Domain and Application, and a read of `Directory.Packages.props`,
  show no cloud, queue, cache or storage library (the report's evidence table).

All are in [ArchitectureTests](../backend/tests/Acme.Ticketing.ArchitectureTests/LayerDependencyTests.cs).

## What is not yet guarded

No test names cloud libraries other than the ones above. `StackExchange_Redis_is_referenced_only_from_infrastructure`
(feature 011) closed the follow-up for the Redis client. If someone adds an AWS SDK or a RabbitMQ client package
to Application, `Application_depends_only_on_domain` does not fail; an architecture test that follows the Polly and
Redis tests is added with each remaining adapter.
