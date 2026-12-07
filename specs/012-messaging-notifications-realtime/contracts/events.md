# Contract: Domain events, ports and delivery rules

Covers FR-1201 to FR-1210. Types are described, not coded; the code is written in the implementation phase.

## Envelope

JSON, UTF-8, camelCase. Same fields as AMQP properties where one exists.

| Field | AMQP property | Rule |
|---|---|---|
| `messageId` | `message-id` | UUID v7, equal to `outbox_messages.id`; unique forever |
| `correlationId` | `correlation-id` | the `X-Correlation-ID` of the request or the job run that caused the change |
| `type` | `type` | one of the seven strings below |
| `version` | header `x-version` | integer, 1 today |
| `occurredAt` | `timestamp` | UTC, microseconds, the time of the change (not of publishing) |
| `tenantId` | header `x-tenant` | the organizer; confirmed against the outbox row by the consumer runner (R117) |
| `data` | body | type-specific, identifiers and counts only |

Extra headers: `x-attempt` (1-based delivery count), `x-target-consumer` (replay only), `traceparent` (W3C). Delivery mode is
persistent. Messages are at most 8 KB.

## Types and `data`

| `type` | `data` |
|---|---|
| `ticket.purchased` | `{ orderId, eventId, ticketTypes: [{ ticketTypeId, quantity }] }` |
| `order.paid` | same |
| `order.cancelled` | same |
| `order.refunded` | same |
| `order.expired` | same |
| `checkin.admitted` | `{ eventId, ticketId, ticketTypeId }` |
| `event.changed` | `{ eventId, kinds: ["title"\|"dates"\|"status"\|"venue"\|"price"\|"capacity"], changedBy }`; `changedBy` is the actor's user id, or `system` |

Never in `data`: names, email, phone, ticket codes, payment details, money amounts.

## Ports (Application)

| Port | Members | Used by |
|---|---|---|
| `IMessagePublisher` | `PublishAsync(MessageEnvelope, string? targetConsumer, CancellationToken)`: returns when the broker has confirmed; throws `MessagePublishException` on timeout or refusal | `OutboxRelayService` |
| `IMessageSubscriber` | `Start(string consumer, IReadOnlyList<string> types, Func<MessageEnvelope, int attempt, CancellationToken, Task<ConsumerResult>> handler)`; stops on host shutdown | consumer hosts |
| `IDomainEventConsumer` | `Name`, `Types`, `Task HandleAsync(MessageEnvelope, CancellationToken)`; throws to fail | `NotificationConsumer`, `LiveUpdateConsumer` |
| `IOutboxStore` | `ClaimAsync(batch, now, claimedBy, claimSeconds)`, `MarkPublishedAsync`, `ReleaseAsync(id, error)`, `PendingStatsAsync()` | relay, health, metrics |
| `IDeadEventStore` | `AddAsync`, `ListAsync`, `GetAsync`, `RequestReplayAsync`, `ClaimReplaysAsync`, `MarkReplayedAsync`, `RemoveAsync` | runner, relay, operations tool |
| `IConsumedMessages` | `TryRecordAsync(consumer, messageId, tenantId)` inside the caller's transaction: false means duplicate | runner |

All async members take and forward a `CancellationToken` (`OBS-06`).

## Delivery rules

1. The relay publishes unpublished rows in id order per batch and marks them published after the confirm. A row can be
   published more than once (crash window, replay): consumers must tolerate it.
2. `ConsumerRunner` order of checks: organizer active → outbox row exists for the envelope's tenant → insert
   `consumed_messages` → run effect → commit. Failure rolls back. Results: success or duplicate → `Ack`; failure with
   attempts left → `Retry(delay)`; failure at the limit, unsupported version, tenant mismatch, unreadable body → `Dead`.
3. Retry delay = `RetryBaseSeconds × 2^(attempt − 1)`, capped by `RetryMaxSeconds`; the RabbitMQ provider maps it to the nearest
   tier queue at or above the delay.
4. A dead result writes `dead_events` and acknowledges the delivery.
5. A replay request published by the relay carries `x-target-consumer` and `x-attempt: 1` and reaches that consumer's queue
   only; other consumers never see it again.

## RabbitMQ topology (provider `RabbitMq`)

| Object | Name | Properties |
|---|---|---|
| Exchange | `acme.events` | topic, durable |
| Exchange | `acme.retry` | direct, durable; routing key = consumer name; target of the tier queues' dead-lettering |
| Queue | `acme.q.notifications`, `acme.q.live-updates` | quorum, durable; bound to `acme.events` by the consumer's types; also bound to the default exchange by name for replays |
| Queue | `acme.q.<consumer>.retry.<n>s` | quorum, durable, `x-message-ttl = n × 1000`, `x-dead-letter-exchange = acme.retry`, dead-letter key = consumer name |

Declarations are idempotent and made at start by publisher and subscriber. A declare that fails because a queue exists with
other arguments is logged as an error and does not stop the service (the relay keeps recording and the outbox keeps events).

## Raising rules (Domain)

An entity adds an event only at a real transition and only once per transition (the table in research R113). Methods that find
the target state already reached refuse or return without raising. Unit tests assert, per entity, one event for the
transition, none for the refused or repeated call, and none when `event.changed` finds no difference.

## Compatibility

Adding an optional field to `data` is not a version change. Removing or retyping a field, or changing the meaning of one, raises
`version`; the consumers keep a reader for every version still in the outbox retention window.
