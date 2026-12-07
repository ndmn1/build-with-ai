# 0026. Domain events through an entity-raised outbox

- Status: Accepted
- Date: 2026-12-06
- Feature: 012-messaging-notifications-realtime
- Related: R113–R120; INT-02, CB-02, DAT-03, TST-05; FR-1201–FR-1210, FR-1231, FR-1232; SC-1201, SC-1202

## Context

Notifications and live updates must follow what happened in the business (a paid order, a refund, an admitted ticket, a changed event)
without slowing or failing the request, and without losing or repeating the effect when a copy crashes or a broker is down. Writing the
change and sending the event are two systems, so they cannot commit together; something must make "committed" and "will be sent" the same fact.

## Decision

- **The entities raise the events.** `Order`, `CheckIn`, `Event` and `TicketType` add a domain event in the same method that already adds
  the audit entry, through the Domain interface `IRaisesDomainEvents` (explicit implementation, not mapped). A state that is already reached
  cannot raise again, so a replayed request or an idempotent no-op raises nothing (FR-1210). Seven types: `ticket.purchased`,
  `order.paid`, `order.cancelled`, `order.refunded`, `order.expired`, `checkin.admitted`, `event.changed`.
- **A save interceptor writes the outbox row.** `OutboxInterceptor` turns every pending event into one `outbox_messages` row added to the
  same context, so the row commits in the same transaction as the change. The actor and the correlation ID come from `ICurrentUser` and
  `ICorrelationContext`; the tenant comes from the entity, never from a request body. With `Messaging:Enabled=false` it only clears the
  pending list: no row, no table touched (FR-1231).
- **A relay on every copy publishes.** `OutboxRelayService` polls (default 500 ms), claims rows with a conditional update (no
  provider-specific SQL), publishes with a broker confirm, and sets `published_at`. A failure releases the claim and opens a circuit
  breaker; the row stays. Delivery is at least once.
- **One envelope, identifiers only.** JSON with `messageId` (the outbox ID), `correlationId`, `type`, `version`, `occurredAt`, `tenantId`
  and a `data` of identifiers and counts: no name, email, phone, ticket code or amount. Consumers read the rest from the database in their
  own tenant scope. An unknown higher version goes to dead events at once.
- **Transport behind two Application interfaces.** `IMessagePublisher` and `IMessageSubscriber`; `RabbitMQ.Client` only in Infrastructure
  (topic exchange `acme.events`, one quorum queue per consumer, publisher confirms, delay-tier retry queues) and an in-process `Memory`
  provider with the same contract for single-copy runs and fast tests.
- **One idempotency rule for every consumer.** `ConsumerRunner` checks the organizer is active, confirms the outbox row exists **for the
  envelope's tenant** (a mismatch is dead with `tenant-mismatch`; this is how FR-1207 holds), then inserts `consumed_messages` and runs the
  effect in the same transaction. Failures retry with doubling delay up to `Messaging:Consumers:MaxAttempts`, then become `dead_events`.
- **Order is not enforced.** Consumers read current state when they run, so out-of-order delivery gives the same result.
- **One purge job** (`messaging-purge`, feature 005 framework) removes published outbox rows, consumed records, dead events and finished
  notification records after their retention; an unpublished outbox row is never purged and one with a dead-event row is kept.

## Alternatives considered

- **Services publish after commit.** A crash between commit and publish loses the event; every write path (request, job, settlement) must remember.
- **Services add outbox rows by hand.** Same discipline problem, and "already in state" has to be re-checked in each service.
- **Change data capture.** Ties events to column shapes and cannot name the actor or the kind of change.
- **In-process mediator dispatch.** Not durable; ADR 0003 chose no mediator.
- **MassTransit, Wolverine, NServiceBus.** Licence or framework opinions out of proportion to two consumers.
- **`SELECT ... FOR UPDATE SKIP LOCKED` or LISTEN/NOTIFY in the relay.** Provider-specific, and a transaction held open during a network call.
- **A database-only queue.** Fails the wording of INT-02 and B02 and leaves no broker seam for SQS/SNS.
- **A seen-set in memory or a Redis marker for idempotency.** Lost on restart or evicted; a database row commits with the effect.
- **Enforced ordering (single active consumer, consistent hash).** Serializes organizers or needs a plugin, and does not survive the Memory provider.

## Consequences

- A change and its event commit together or not at all; a broker outage delays events and loses none.
- Every copy relays and consumes; two copies never handle the same message at the same time, and a repeat is recognized by the unique record.
- The write path is unchanged apart from one extra row per event, and none when the capability is off.
- Operators handle failures with the `ticketing-ops` tool (ADR 0029); the tables are additive and migrated by the usual route (`DAT-03`).
- The whole suite runs with messaging off, in memory, on a real broker and with the broker unreachable (`ACME_TEST_MESSAGING`, three CI legs).

## Residual risks

- Two copies can notify "refunded" before "paid" for one order; each message is true when sent (R118, R140.2).
- Polling costs one indexed query per copy every 500 ms while idle; tunable by settings (R140.7).
- At-least-once delivery means consumers must stay idempotent; a new consumer must go through `ConsumerRunner`.
