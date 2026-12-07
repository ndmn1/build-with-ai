# Implementation Plan: Domain Events, Notifications and Live Updates

**Branch**: `012-messaging-notifications-realtime` | **Date**: 2026-12-06 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `specs/012-messaging-notifications-realtime/spec.md`

## Summary

Three optional capabilities, each off by default and each leaving the service exactly as it was when off.

1. **Events (INT-02).** `Order`, `CheckIn`, `Event` and `TicketType` raise domain events in their own methods, where they already
   add audit entries. A save interceptor turns pending events into `outbox_messages` rows in the same save, so a change and its
   event commit together or not at all (FR-1201, FR-1210). A relay on every copy claims unpublished rows, publishes them to
   RabbitMQ with confirms, and marks them published; a crash or an outage leaves them waiting (FR-1203, FR-1232). Every consumer
   runs inside one `ConsumerRunner`: it confirms the organizer from the database, records `consumed_messages` in the same
   transaction as the effect (a duplicate is dropped), retries through delay-tier queues, and writes `dead_events` at the limit.
   An operator tool replays them by marking rows that the service's own relay republishes (R113–R120).
2. **Notifications (INT-06).** The `notifications` consumer only plans: it writes `notification_messages` rows (attendee
   confirmation on order paid; organizer alerts by each user's own subscriptions; a derived sold-out alert) under a daily cap.
   A separate dispatcher claims due rows and sends through `INotificationSender` per channel (SMTP via MailKit, AWS SNS for SMS,
   recording fakes). Transient failures retry with growing gaps; a per-channel circuit breaker stops claiming during a provider
   outage so an hour of downtime burns no attempts (R121–R128). Organizer administrators manage settings, per-user alerts, test
   messages and retries through new endpoints.
3. **Live updates (INT-07).** A SignalR hub at `/api/v1/live`, authenticated like the API, adds each connection to groups by update
   kind according to the user's permissions; the `live-updates` consumer reads current figures, coalesces, and sends to
   `tenant × kind` groups through a Redis backplane so every copy's subscribers receive them (R129–R132).

Decisions and rejected alternatives: [research.md](research.md) (R113–R140). Points that need the user's eye are listed under
"Points for review".

## Technical Context

**Language/Version**: C# 14 / .NET 10 (LTS), SDK pinned in `global.json` (unchanged)

**Primary Dependencies**: as in 011, plus (central versions in `Directory.Packages.props`, lock files updated on purpose in this
feature, each referenced only by the layer named): `RabbitMQ.Client` 7.3.0 (Infrastructure), `MailKit` 4.18.2 (Infrastructure),
`AWSSDK.SimpleNotificationService` 4.1.0.3 (Infrastructure), `Microsoft.AspNetCore.SignalR.StackExchangeRedis` 10.0.15 (Api;
SignalR itself is in the ASP.NET Core shared framework). Tests add `Testcontainers.RabbitMq` 4.17.0 and
`Microsoft.AspNetCore.SignalR.Client` 10.0.15; Mailpit runs as a generic Testcontainers container. Versions were found on NuGet
on 2026-12-06 and T001 re-checks them. No MassTransit, no template engine, no Polly.

**Storage**: PostgreSQL 18 via EF Core 10, one additive migration `AddMessagingNotificationsLive` with nine tables
([data-model.md](data-model.md)). RabbitMQ (quorum queues, no data of record) carries events; Redis carries SignalR backplane
pub/sub only (no keys). The database stays the source of truth.

**Testing**: xUnit v3, NSubstitute, Shouldly, Testcontainers (PostgreSQL, Redis, RabbitMQ, Mailpit), Respawn, ArchUnitNET,
`FakeTimeProvider`, the SignalR client, and the TCP fault proxy from feature 011 for broker, SMTP and Redis cuts. Two `ApiFactory`
instances on one database stand for two copies. The existing suite runs with all three switches off, on, and on with each provider
unreachable ([research R138](research.md)).

**Target Platform**: Linux container (chiseled, non-root), unchanged, plus `/app/ops/` for the operations tool and `templates/`.
New outbound connections: RabbitMQ, SMTP, AWS SNS, Redis (backplane).

**Project Type**: Web service (REST API + SignalR hub + in-process workers) with one added console tool.

**Performance Goals**: SC-1203 request p95 with notifications on and the provider down at most 10 % above off (the request path
adds one INSERT of an 8 KB-or-less row per event, nothing else). SC-1206 live update within 3 s at p95 across copies. SC-1205
confirmation within 1 minute for 99 % of paid orders (polls at 0.5 s and 1 s, so seconds in practice). SC-1204 drain within 15
minutes after an outage of up to an hour.

**Constraints**: 0 build warnings. No existing endpoint, field, status code, header or error changes; the OpenAPI document only
gains paths. The tenant comes only from the token or the job; consumers confirm it in the database. Events, logs, metrics and
messages carry no personal data beyond masked values (`data` holds identifiers and counts). A provider failure never changes a
request. Switch off means "as before this feature": no worker, no hub route, no table read or written on the request path.

**Scale/Scope**: 10 new REST operations, 1 hub with 6 server messages, 7 event types, 2 consumers, 2 hosted workers (relay,
dispatcher) plus 2 consumer hosts, 1 purge job, 2 port pairs (`IMessagePublisher`/`IMessageSubscriber`, `INotificationSender`),
3 settings sections, 3 meters, 3 readiness checks, 9 tables, 1 migration, 2 permissions, 4 packages, 1 operations project,
4 ADRs (0026–0029). `INT-02`, `INT-06`, `INT-07` go from `Deferred` to `Pass` in the compliance report.

No `NEEDS CLARIFICATION` remains. All open choices are resolved in [research.md](research.md).

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Principle | How this plan complies | Status |
|---|---|---|
| **I. Clean Architecture & One Composition Root** | Domain gets framework-free event records and `IRaisesDomainEvents`. Application holds the ports (`IMessagePublisher`, `IMessageSubscriber`, `IDomainEventConsumer`, `INotificationSender`, `IOutboxStore`, `IDeadEventStore`, `IConsumedMessages`), `ConsumerRunner`, both consumers, the planner, renderer, coalescer and options, so they count toward the 80 % gate. Infrastructure holds RabbitMQ, Memory bus, MailKit, SNS, the EF stores, the interceptor, the relay and dispatcher hosts and the migration. Api holds the controllers, validators, the hub and its tracker. Registration goes through `AddApplication()`, `AddInfrastructure()` and `AddApi()`; `Program.cs` is unchanged (`CB-03`). Request DTO to command and entity to response use Mapperly (`A03`); preferences and settings go through entity factory and behavior methods. New architecture tests keep `RabbitMQ.Client`, `MailKit`, `AWSSDK.*` and the SignalR Redis package out of Domain and Application and confine them to their layer (`TST-05`). One added project, `Acme.Ticketing.Operations`, is justified in Complexity Tracking. | ✅ with note |
| **II. Tenant Isolation (NON-NEGOTIABLE)** | Every new tenant-owned table has `TenantId` and the named `Tenant` query filter. Events carry the tenant; a consumer builds its tenant scope from the envelope and then confirms the message exists in `outbox_messages` for that tenant, so message content alone is never trusted (R117). Queued messages, notification rows, caps, sold-out marks and live groups (`t:<tenant>:<kind>`) are tenant-scoped; group names are built on the server from the validated claim (R129). The relay, dispatcher, purge job and operations tool read across tenants by ignoring only the `Tenant` filter, the precedent of `EfJobWorkSource` (Complexity Tracking). Cross-organizer reads on the new endpoints are 404. `TST-04` matrix for all 10 operations; SC-1207 test with 5 organizers and mixed roles for events, messages and live updates. | ✅ with note |
| **III. Secure by Default** | Every new endpoint requires authentication and a permission policy (`notifications:read`, `notifications:manage`, admin only); the hub uses the fallback policy plus the active-organizer requirement and closes on token expiry; the query-string token is off by default. The three new secrets (RabbitMQ string, SMTP password, backplane string) follow `SEC-04` and join `docs/operations/secrets.md`. Contact details are masked in logs, audit, metrics, errors and API output (`SEC-05`); a ticket code appears only in the attendee's own confirmation. Templates have no logic and escape per channel. Test messages are rate limited (`API-11`). Provider containers bind to localhost. CI scans stay (`SEC-08`). | ✅ |
| **IV. Audit Trail & Data Integrity** | Settings and preference changes write audit records in the same save (`SEC-07`) via `IRecordsAuditEvents`, masked. Events are recorded in the transaction of the change, so there is no gap between a change and its event (the core of FR-1201). New entities derive from the base (UUID v7, stamps, concurrency token); the operational records (`outbox_messages`, `consumed_messages`, `dead_events`, `notification_messages`, daily counts, sold-out marks) are Infrastructure rows like `JobLease` (Complexity Tracking). Stale update is 409 by body `version` (`DAT-04`); unique violations map to 409 (`DAT-05`). One additive migration, not auto-applied in Production (`DAT-03`). The dev seeder is idempotent (`DAT-06`). | ✅ with note |
| **V. Uniform API Contract** | New resources are kebab-case plural under `/api/v1`; `PUT` replaces (idempotent), `DELETE` is 204, create is 201 with `Location`, accepted work is 202 with `Location`; envelope and ProblemDetails everywhere; FluentValidation on every body; offset pages with allow-listed filters and sorts, unknown field 400; the retry action is a named non-CRUD sub-resource like `/pay`. Three problem types are added. OpenAPI documents the new paths with the 400/401/403/404/409/422/429 responses. Nothing existing changes (SC-1208). | ✅ |
| **VI. Observable & Resilient Operations** | Messaging: publisher and subscriber behind application interfaces so SQS/SNS can replace RabbitMQ; the envelope has `messageId`, `correlationId`, `type`, `version`, `occurredAt`; consumers are idempotent; failures go to a dead place (the `dead_events` table, with replay) and RabbitMQ runs in Compose (`INT-02`). Notifications: `INotificationSender` per channel, sent from a background worker, templates outside the code, retries without blocking the request, fakes locally (`INT-06`). Real-time: authenticated hub, per-user-and-tenant filtering on the sending side, Redis backplane for several copies (`INT-07`). `ILogger<T>` with source-generated messages, correlation ID in the scope of every delivery and carried in the envelope (`OBS-01`, `OBS-02`); three meters on the existing OTLP export (`OBS-05`); `Degraded`-only readiness checks per capability (`OBS-04`); all async calls forward the token and shutdown leaves deliveries unacknowledged, not lost (`OBS-06`). Background work follows `INT-01`: own DI scope per run, correlation ID, retry limit, tenant-scoped, clean stop. The providers are called through typed adapters with timeouts, breakers and fakes, following `INT-03`'s pattern. | ✅ |
| **VII. Verified Quality & Delivery** | Typed options for three sections validated at start with the key named, nothing required while off (`CB-04`). Packages central and locked (`CB-08`). Format and 0 warnings (`CB-06`, `CB-07`). Application logic is unit-tested so Domain + Application coverage stays at or above 80 % (`TST-01`, `TST-02`). Integration tests on Testcontainers cover every capability on, off and with its provider down, two copies, and every role (`TST-03`). Compose gets a `messaging` profile (`DEL-01`). README, architecture, integrations, operations docs, ADRs 0026–0029 and the compliance report are updated (`DEL-05`, `OPS-04`). | ✅ |
| **VIII. Frontend Apps** | N/A: backend-only. The hub contract in [contracts/live-hub.md](contracts/live-hub.md) is what features 008 and 010 will use; no frontend exists yet, so no generated client changes. | N/A |
| **Stack table** | `B02` RabbitMQ behind an interface; `B06` Email + SMS (SMTP and SNS, recording fakes); `B07` SignalR; `B08` AWS-compatible behind interfaces (SNS only in Infrastructure, SMTP works with SES); `B01` in-process workers; `DEV01` Compose; `O01`–`O03`, `T01`–`T03` unchanged. | ✅ |
| **Phase 2 / 3 deferrals** | `INT-05` and `SEC-03` untouched. A message with an attachment or a ticket PDF would need `INT-05`; confirmations carry the ticket code as text only, so no seam is needed now. `OPS-01` to `OPS-03`: broker sizing, mail domain setup (SPF, DKIM), SNS spending limits and Redis high availability stay with the deployment; the runbook lines are in `docs/operations/messaging.md`. | ✅ |

**Gate result (pre-research)**: PASS against constitution v1.2.0. `configuration.md` and the checklist agree with the plan: `B02`,
`B06`, `B07` are not `None`, `INT-02`, `INT-06` and `INT-07` are `Yes`. No source of truth disagrees. Two wording points differ
slightly and are noted, not hidden: the constitution says "dead-letter queue" and the plan's dead place is a table
(R119: it keeps the payload link, tenant, replay state and retention in one queryable place and works for both providers); and
INT-06 says "sent from a background job", which the plan reads as a background worker (R123), not a job on the 005 lease
framework, because a lease would limit sending to one copy at a time and add a lease-length delay after a crash.

**Gate result (post-design re-check)**: PASS. [data-model.md](data-model.md) keeps contact details out of events and out of
stored messages (masked reference, address only for a test message and cleared afterwards), and [contracts/](contracts/) fix the
envelope, ports, endpoints, hub groups, settings and metric vocabulary. Guarantees weaker than the spec's wording in narrow cases
are in R140 and in "Points for review".

## Points for review

These are decisions the user may want to change before `/speckit-tasks`.

1. **FR-1218 vs. an Assumption.** FR-1218 says message records are readable by administrators only; the Assumptions say the event
   manager "can read recent results". The plan follows the requirement (`notifications:read` only for `organizer-admin`).
   Giving the event manager read access is one line in `RolePermissions` and a spec edit.
2. **Event changes on live screens need `events:write`.** Door staff hold `events:read`, and the clarification says they get
   only attendance and availability, so `event-changes` is gated by `events:write` (administrator and event manager).
3. **"Sender identity".** Read as a global verified `Notifications:Email:FromAddress` plus, per organizer, display name,
   reply-to and SMS sender ID. A per-organizer `From` address is not offered (spoofing risk, provider verification).
4. **Exactly once at the provider is bounded.** FR-1217 says no second copy "under any circumstance". SMTP and SNS SMS have no
   idempotency API, so a crash between the provider's acceptance and the status write sends again, with the same provider
   reference (R123, R140). Everything else is exactly once.
5. **Order of events** (FR-1208) is met by making consumers order-independent, not by ordering delivery (R118).
6. **No self-service for non-administrators** and no per-attendee preference (FR-1220 names the administrator).
7. **SMS to attendees records `skipped: no-contact`** until a buyer phone exists; no purchase-flow change (spec Assumptions).
8. **SNS is tested against a fake client, not AWS**; the compliance report will say so (R124).
9. **Hub authentication** is the `Authorization` header; a browser WebSocket needs the opt-in query-string token. How feature 008
   reaches the hub (proxy over SSE or long polling) is decided there (R129).
10. **A fifth project**, `Acme.Ticketing.Operations`, for the dead-event tool (the clarification asks for a command-line tool).

## Checklist items exercised by this feature

| Area | Items | Evidence added | Status change |
|---|---|---|---|
| Integrations | INT-02 | Publisher and subscriber ports; RabbitMQ and Memory adapters; envelope fields; idempotent consumers; dead events with replay; local broker in Compose; "same message delivered twice is processed once" tests | Deferred → Pass |
| Integrations | INT-06 | `INotificationSender` per channel; background dispatcher; file templates; retries; "request succeeds with the provider down" tests; Mailpit locally | Deferred → Pass |
| Integrations | INT-07 | Authenticated hub; groups by tenant and permission; Redis backplane; "client receives only its own events" tests | Deferred → Pass |
| Integrations | INT-03, INT-08 | Provider adapters with timeout, breaker, error mapping and fakes; AWS SDK only in Infrastructure | evidence |
| Security | SEC-01, SEC-02, SEC-06 | Policies on 10 operations and the hub; isolation tests | evidence |
| Security | SEC-04, SEC-05 | Three new secret settings; masking of contact details and ticket codes | evidence |
| Security | SEC-07 | Audit of settings and preferences in the same save | evidence |
| Observability | OBS-01, OBS-02, OBS-04, OBS-05, OBS-06 | Source-generated logs with correlation; three readiness checks; three meters; clean shutdown | evidence |
| API | API-01 to API-15 (as applicable) | New resources follow the Events pattern; 202 with `Location` | evidence |
| Data | DAT-01, DAT-03, DAT-04, DAT-05, DAT-06 | Migration, constraints, concurrency, seeder | evidence |
| Architecture | CB-02, CB-03, TST-05 | Interfaces in Application; one `Add<Layer>()` each; package confinement tests | evidence |
| Testing | TST-02, TST-03, TST-04 | Coverage gate with the new Application code; Testcontainers suites; authorization matrix | evidence |
| Delivery / Ops | CB-04, DEL-01, DEL-05, OPS-04 | Validated options; Compose profile; README, ADRs 0026–0029, operations docs, report | evidence |

## Project Structure

### Documentation (this feature)

```text
specs/012-messaging-notifications-realtime/
├── spec.md
├── plan.md                         # This file
├── research.md                     # Phase 0 decisions (R113–R140)
├── data-model.md                   # Events, nine tables, status changes, vocabulary
├── quickstart.md                   # Run it, see the three paths, break it, recover
├── contracts/
│   ├── events.md                   # Envelope, types, ports, delivery rules, RabbitMQ topology
│   ├── notifications-api.md        # 10 REST operations, validation, errors, matrix
│   ├── live-hub.md                 # Endpoint, groups, messages, roles, client rules
│   ├── settings.md                 # Messaging, Notifications, Live, Jobs:MessagingPurge, secrets, startup rules
│   ├── telemetry.md                # Meters, log events, traces, health checks
│   └── operations-cli.md           # ticketing-ops commands
├── checklists/requirements.md
└── tasks.md                        # Phase 2 output (/speckit-tasks, not created here)
```

### Source Code (repository root)

```text
backend/src/Acme.Ticketing.Domain/
├── DomainEvents/                          # new: DomainEvent, TicketPurchased, OrderPaid, OrderCancelled, OrderRefunded,
│                                          #      OrderExpired, CheckInAdmitted, EventChanged, EventChangeKind
├── Common/IRaisesDomainEvents.cs          # new
├── Orders/Order.cs, CheckIns/CheckIn.cs, Events/Event.cs, TicketTypes/TicketType.cs   # raise events at transitions
└── Notifications/                         # new: NotificationSettings, AlertPreference, AlertSubscription, AlertKind, ChannelId rules

backend/src/Acme.Ticketing.Application/
├── Messaging/                             # new
│   ├── MessageEnvelope.cs, MessagingOptions.cs, MessagingTelemetry.cs
│   ├── IMessagePublisher.cs, IMessageSubscriber.cs, IDomainEventConsumer.cs, ConsumerResult.cs
│   ├── IOutboxStore.cs, IDeadEventStore.cs, IConsumedMessages.cs
│   ├── EnvelopeSerializer.cs              # type + version readers
│   ├── ConsumerRunner.cs                  # organizer check, tenant confirm, idempotency, retry, dead
│   └── DeadEventService.cs                # list, show, replay, remove (used by the tool)
├── Notifications/                         # new
│   ├── NotificationOptions.cs, NotificationTelemetry.cs, ContactMask.cs, ReasonCodes.cs
│   ├── INotificationSender.cs, OutgoingMessage.cs, SendOutcome.cs
│   ├── INotificationStore.cs, IAttendeeContactReader.cs
│   ├── NotificationConsumer.cs            # planning, sold-out, daily cap
│   ├── NotificationDispatcher.cs          # claim, render, send, outcome, breaker rule
│   ├── TemplateRenderer.cs, TemplateCatalog.cs
│   ├── NotificationSettingsService.cs, AlertPreferenceService.cs, NotificationMessageService.cs
│   └── Models and Mapperly mappers
├── Live/                                  # new
│   ├── LiveOptions.cs, LiveTelemetry.cs, LiveKinds.cs (kind ↔ permission, one place)
│   ├── ILiveSender.cs, ILiveFigures.cs
│   ├── LiveUpdateConsumer.cs, LiveCoalescer.cs
├── Identity/Permissions.cs, RolePermissions.cs   # notifications:read, notifications:manage
├── Jobs/MessagingPurgeJob.cs, JobsOptions.cs     # purge job and its options
└── DependencyInjection.cs                 # options, services, consumers, purge job

backend/src/Acme.Ticketing.Infrastructure/
├── Messaging/                             # new
│   ├── OutboxInterceptor.cs, EfOutboxStore.cs, EfDeadEventStore.cs, EfConsumedMessages.cs
│   ├── OutboxRelayService.cs              # hosted: claim, publish, replay, backoff, breaker
│   ├── RabbitMqPublisher.cs, RabbitMqSubscriber.cs, RabbitMqTopology.cs, RabbitMqConnection.cs
│   ├── MemoryMessageBus.cs
│   ├── ConsumerHostedService.cs           # starts each consumer's subscription after the initializer
│   ├── MessagingHealthCheck.cs, MessagingLog.cs
│   └── MessagingServiceCollectionExtensions.cs   # AddMessaging(configuration), from AddInfrastructure
├── Notifications/                         # new
│   ├── EfNotificationStore.cs, EfNotificationSettingsRepository.cs, EfAlertPreferenceRepository.cs
│   ├── NotificationDispatchService.cs     # hosted: poll and dispatch
│   ├── SmtpEmailSender.cs, SnsSmsSender.cs, RecordingSender.cs
│   ├── FileTemplateSource.cs, AttendeeContactReader.cs
│   ├── NotificationsHealthCheck.cs, NotificationLog.cs
│   └── NotificationsServiceCollectionExtensions.cs
├── Live/                                  # new
│   ├── EfLiveFigures.cs, LiveLog.cs, LiveHealthCheck.cs
├── Resilience/CircuitBreaker.cs           # moved from Caching, namespace change only
├── Persistence/Configurations/            # Outbox, ConsumedMessage, DeadEvent, NotificationSettings, AlertPreference,
│                                          # NotificationMessage, DailyCount, SoldOutMark
├── Persistence/Migrations/…AddMessagingNotificationsLive.cs
├── Persistence/Seeding/DevDataSeeder.cs   # sample settings and one alert preference
└── DependencyInjection.cs                 # one added line: AddMessaging (which adds the other two)

backend/src/Acme.Ticketing.Api/
├── Controllers/V1/NotificationSettingsController.cs, AlertPreferencesController.cs, NotificationMessagesController.cs
├── Contracts/Notifications/…              # request and response records, validators
├── Live/LiveHub.cs, LiveSender.cs, LiveConnectionTracker.cs, LiveSetup.cs
├── Security/RateLimitingSetup.cs          # notification-test policy
├── Observability/OpenTelemetrySetup.cs, SensitiveDataMasking.cs, LoggingMaskOptions.cs   # meters, masked names
├── Infrastructure/ProblemTypes.cs         # three new types
├── appsettings.json                       # Messaging, Notifications, Live defaults (all Enabled false)
└── templates/en/…                         # shipped default templates

backend/src/Acme.Ticketing.Operations/     # new console project: ticketing-ops (contracts/operations-cli.md)

backend/tests/
├── Acme.Ticketing.UnitTests/Messaging|Notifications|Live|Domain/…
├── Acme.Ticketing.ArchitectureTests/      # package confinement, Operations dependencies, hub types only in Api
└── Acme.Ticketing.IntegrationTests/Messaging|Notifications|Live|Operations/…

docker-compose.yml, .env.example                   # rabbitmq and mailpit (profile messaging), keys
backend/Directory.Packages.props, Dockerfile       # packages, locks; ops tool and templates in the image
docs/ (adr 0026–0029, integrations, architecture, live-updates, operations/messaging, operations/notifications,
       operations/secrets, compliance-report), README.md, CLAUDE.md (Phase 1 count and feature table)
```

**Structure Decision**: the existing four-project backend plus one console project. Everything that decides what an event is,
when a delivery is a duplicate, how a message is planned, rendered and retried, and which update goes to which group is plain C#
in Application against ports, so it is unit-tested and counted in coverage. Everything that knows RabbitMQ, SMTP, SNS, EF or the
host loop is in Infrastructure; SignalR types are in Api, which is where ASP.NET Core is allowed.

## Complexity Tracking

| Violation / exception | Why Needed | Simpler Alternative Rejected Because |
|---|---|---|
| A fifth project `Acme.Ticketing.Operations` (principle I names four, `P02`) | The clarification asks for an operator command-line tool that lists and replays dead events; `Program.cs` may only call `Add<Layer>()` methods, so a sub-command in the Api cannot live there | A hidden mode of the Api binary breaks the composition-root rule; SQL snippets in a document are not a tool; an admin endpoint was excluded by the clarification |
| Operational tables that are not domain entities: `outbox_messages`, `consumed_messages`, `dead_events`, `notification_messages`, `notification_daily_counts`, `sold_out_marks` (no UUID v7 stamps, audit or concurrency token on most) | They are delivery bookkeeping that must commit with the business change or the consumer's effect, and survive restarts and outages; `JobLease` and `cache_epoch` are the precedents | Entities with stamps and audit would write an audit row per delivery, which is noise; keeping them in memory or Redis loses them on restart, which is the failure FR-1203 forbids |
| Cross-organizer reads (ignoring only the `Tenant` filter) in the relay, dispatcher, purge job and operations tool (principle II) | Delivery workers must find work for every organizer; the operator tool must see all dead events. Every handler then sets the tenant scope from the stored row before touching business data | One worker per organizer does not scale and still needs the list of organizers; per-tenant queues need dynamic topology. `EfJobWorkSource` already established the pattern |
| Domain classes change (`Order`, `CheckIn`, `Event`, `TicketType` raise events) although business rules do not | Raising where the transition happens is what makes FR-1210 hold for requests, jobs and settlement alike | A service-level publisher must be remembered on every write path and re-check "already in state" in each (R113) |
| Four new packages across three layers | RabbitMQ, SMTP, AWS SNS and the SignalR Redis backplane have no library in the shared framework | Hand-written AMQP or SMTP is unsafe; skipping the backplane fails `INT-07`; a vendor SMS API is not B08 |
| A shared queue plus backplane for live updates (not a queue per copy) | Makes "one live-update step per event" meaningful and satisfies the constitution's backplane rule (R131) | Per-copy queues need no backplane but defeat the idempotency rule and are lost with the copy |
| Hand-written template renderer (about 80 lines) | Placeholder substitution with per-channel escaping and no logic is all that is needed, and it cannot execute template code | A template engine brings logic, includes and an injection surface for no benefit at two kinds of message |
| `Messaging:WorkersEnabled` plus per-capability `Enabled` (four switches in total) | An API-only copy must be possible, as with `Jobs:Enabled` | Without it every copy sends and consumes, which blocks a deployment with separate API and worker pools |
