# Integrations

For a developer who has to add a cloud or infrastructure integration (a queue, a cache, object storage,
notifications, real-time updates; all but object storage are built). It shows where each one plugs in, what it replaces and what stays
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

## The integrations: built and deferred

Queue, cache, notifications and real-time are **built** (features 011 and 012); object storage (`INT-05`) is Phase 2 and not built. Service-to-service auth (`SEC-03`) is the other deferred item. Decisions are in
[configuration.md](../configuration.md) (`B02`, `B04`–`B07`; `B08` is "AWS-compatible, behind interfaces").

| Integration (checklist item) | Interface | Provider folder | Development emulator | Tenant rule |
|---|---|---|---|---|
| Queue (`INT-02`), RabbitMQ + Memory (**built**, feature 012) | `IMessagePublisher`, `IMessageSubscriber`, `IDomainEventConsumer`, `IOutboxStore` in `Application/Messaging` | `Infrastructure/Messaging/` | RabbitMQ container in Compose (profile `messaging`), or the in-process `Memory` provider | A message carries the tenant and the correlation ID; the consumer runner confirms the tenant against the stored outbox row and sets the tenant scope per message |
| Cache (`INT-04`), memory + Redis (**built**, feature 011) | `IReadCache` in `Application/Caching`; the venue, event and ticket type services are decorated (`CachedVenueService`, `CachedEventService`, `CachedTicketTypeService`) | `Infrastructure/Caching/` | Redis container in Compose | Every key starts with the tenant ID |
| Object storage (`INT-05`), S3-compatible | File storage: *to add (proposal)* | `Infrastructure/Storage/` *(proposal)* | MinIO container in Compose | Every path starts with the tenant ID |
| Notifications (`INT-06`), email + SMS (**built**, feature 012) | `INotificationSender` per channel, the planner and dispatcher ports in `Application/Notifications` | `Infrastructure/Notifications/` | Mailpit container for email; `Recording` providers; SNS tested against a fake client | Rows are tenant-owned; recipients are references and masked values; a send runs in the organizer's scope |
| Real-time (`INT-07`), SignalR + Redis backplane (**built**, feature 012) | `ILiveSender`, `ILiveFigures` in `Application/Live`; the hub itself is in `Api/Live` | `Infrastructure/Live/` and `Api/Live/` | In-process hub (`Live:Backplane:Provider=None`); Redis for more than one copy | Groups are `t:<tenant>:<kind>`, built only by `LiveKinds` |

### Queue (`INT-02`)

Built in feature 012 ([ADR 0026](adr/0026-domain-events-through-an-entity-raised-outbox.md), [ADR 0029](adr/0029-an-operations-tool-for-dead-events.md)). Entities raise domain events, a save
interceptor writes them to `outbox_messages` in the same transaction, and a relay publishes them through `IMessagePublisher`; consumers implement `IDomainEventConsumer` and are wrapped by the one `ConsumerRunner`
(tenant check, `consumed_messages` idempotency, retry and dead events). To add a consumer: implement `IDomainEventConsumer` (a name and the event types it handles) and register it as scoped in Application's `DependencyInjection`; the hosting service starts a subscription for every registered consumer. To replace RabbitMQ
with SQS and SNS: implement the two transport interfaces; Application, Domain and the consumers do not change. `RabbitMQ.Client` is referenced only from Infrastructure
(`Broker_mail_and_cloud_sdk_packages_are_referenced_only_from_infrastructure`). Order expiry, payment settlement and the idempotency purge still run in-process behind `IJobWorkSource`,
`IJobLeaseStore` and `IOrderSettlement` ([ADR 0020](adr/0020-in-process-jobs-with-database-lease.md)). Operations: [operations/messaging.md](operations/messaging.md).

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
pushed invalidation, which the events of feature 012 now make possible (a consumer could replace the scope token).

### Object storage (`INT-05`)

Venue and event images and ticket PDFs. `Venue` can gain an image reference without changing existing
fields; the store hides bucket names and the vendor SDK.

### Notifications (`INT-06`)

Built in feature 012 ([ADR 0027](adr/0027-notifications-plan-then-dispatch-with-an-outage-safe-retry-rule.md)). Nothing is called from the request path: the `notifications` consumer plans rows from the events, and a
dispatcher sends them through `INotificationSender` (one per channel: `Smtp` with MailKit, `Sns` with the AWS SDK, and a `Recording` sender for each), under a timeout and a per-channel circuit breaker.
A third channel is a new sender plus templates. MailKit and the AWS SDK are referenced only from Infrastructure. SNS is verified against a fake client in this release, not against AWS.
Operations: [operations/notifications.md](operations/notifications.md).

### Real-time (`INT-07`)

Built in feature 012 ([ADR 0028](adr/0028-live-updates-signalr-groups-by-update-kind-and-a-redis-backplane.md)). The `live-updates` consumer reads current figures and sends them through `ILiveSender`; the SignalR hub and the Redis
backplane live in Api (`Api/Live`), and `StackExchange.Redis` is touched there only by `LiveSetup` (a narrow, tested exception). The client contract is [live-updates.md](live-updates.md).

## What stays unchanged

For each integration, adding a provider changes only Infrastructure (the provider folder and
`AddInfrastructure`) plus a new interface file in Application:

| Integration | Unchanged |
|---|---|
| Queue | The three job bodies in `Application/Jobs`; controllers; the services (events are raised by entities and written by an interceptor, so no service gained a line) |
| Cache | Domain; `EventService`, `VenueService`, `TicketTypeService`, `OrderService` (the decorators wrap them behind the same interfaces); controllers |
| Object storage | Domain entities' existing fields; existing use cases; controllers |
| Notifications | Existing use case results and the request path (nothing is called from it); the new endpoints are additive |
| Real-time | Existing use cases and controllers (the hub is a new endpoint) |

## Checks that keep the rule true

- `Domain_assembly_references_no_package_or_other_layer` fails if Domain references any package.
- `Application_depends_only_on_domain` fails if Application references Infrastructure, Api, EF Core,
  ASP.NET Core or Npgsql.
- `Polly_and_http_resilience_are_referenced_only_from_infrastructure`, `Npgsql_is_referenced_only_from_infrastructure`
  and `NodaTime_is_referenced_only_from_infrastructure` keep those libraries in Infrastructure.
- `Broker_mail_and_cloud_sdk_packages_are_referenced_only_from_infrastructure` keeps `RabbitMQ.Client`, `MailKit` and `AWSSDK.*` in Infrastructure;
  `SignalR_hubs_and_the_signalr_redis_package_are_referenced_only_from_api` keeps SignalR in Api; `StackExchange_Redis_is_referenced_only_from_infrastructure`
  allows one explicit exception, `Api.Live.LiveSetup` (the SignalR Redis backplane needs a client configuration object);
  `Operations_depends_on_application_and_infrastructure_only_and_nothing_in_src_depends_on_it` pins `ticketing-ops`; `LiveGroupNameTests` pin group names to `LiveKinds`;
  `CommittedSecretsTests` checks that no committed settings file holds a secret.
- A recorded `dotnet list package` of Domain and Application, and a read of `Directory.Packages.props`,
  show no cloud, queue, cache or storage library (the report's evidence table).

All are in [ArchitectureTests](../backend/tests/Acme.Ticketing.ArchitectureTests/LayerDependencyTests.cs).

## What is not yet guarded

No test names a cloud library outside the ones above; an architecture test that follows them is added with each remaining adapter (object storage will need one for the S3 client).
