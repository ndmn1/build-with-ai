# Contract: Metrics, logs, traces and health

Covers FR-1234 and FR-1235. Meters are added to `OpenTelemetrySetup` (OBS-05). Tags come from closed lists; no instrument or log
tag ever holds a tenant, user, organizer name, recipient, order id or ticket code.

## Meter `Acme.Ticketing.Messaging`

| Instrument | Type | Tags | Meaning |
|---|---|---|---|
| `messaging.events.recorded` | counter | `type` | outbox rows written (counted after the save succeeds) |
| `messaging.events.published` | counter | `type` | confirmed by the broker |
| `messaging.events.publish_failures` | counter | `reason` (`timeout`, `refused`, `breaker-open`, `connection`) | relay failures |
| `messaging.outbox.pending` | observable gauge | – | unpublished rows (sampled by the relay) |
| `messaging.outbox.oldest_age` | observable gauge, seconds | – | age of the oldest unpublished row |
| `messaging.consumer.deliveries` | counter | `consumer`, `outcome` (`processed`, `duplicate`, `retried`, `dead`, `skipped`) | per delivery |
| `messaging.consumer.duration` | histogram, ms | `consumer` | handler time |
| `messaging.dead.count` | observable gauge | `consumer` | rows in `dead_events` not removed |

## Meter `Acme.Ticketing.Notifications`

| Instrument | Type | Tags | Meaning |
|---|---|---|---|
| `notifications.messages` | counter | `channel`, `status` (`queued`, `sent`, `retrying`, `failed`, `skipped`), `reason` (reason code or `none`) | state changes |
| `notifications.send.duration` | histogram, ms | `channel`, `result` (`sent`, `transient`, `permanent`) | provider call time |
| `notifications.breaker.state` | observable gauge | `channel` | 0 closed, 1 half-open, 2 open |
| `notifications.queue.depth` | observable gauge | `channel` | rows `queued` or `retrying` and due |

## Meter `Acme.Ticketing.Live`

| Instrument | Type | Tags | Meaning |
|---|---|---|---|
| `live.subscribers` | up-down counter | – | connections on this copy |
| `live.subscribers.refused` | counter | `reason` (`user-limit`, `organizer-limit`) | refused at connect |
| `live.updates.sent` | counter | `kind` | handed to the hub |
| `live.updates.dropped` | counter | `reason` (`timeout`, `backplane`, `too-large`, `organizer-inactive`) | not delivered |
| `live.updates.coalesced` | counter | `kind` | replaced by a newer update before sending |

## Log events

Source-generated through `ILogger<T>` (`OBS-01`), the envelope's `correlationId` in scope for every delivery (`OBS-02`),
repeating warnings rate-limited. Event ID ranges are taken from the first free block when the code is written (feature 011
used 11xx; the jobs 5001 and 5002); the table shows the level and the message, not the number.

| Level | Message (structured properties in braces) |
|---|---|
| Information | Messaging is on, provider `{Provider}`; workers `{Workers}` (once, at start); same for Notifications and Live |
| Information | Event `{Type}` `{MessageId}` published; delivery `{Consumer}` `{Outcome}` (Debug when `processed`) |
| Warning | Outbox publish failed `{Reason}`; broker unreachable, events wait in the outbox `{Pending}` (rate limited) |
| Warning | Consumer `{Consumer}` failed `{MessageId}` attempt `{Attempt}`; retry in `{Delay}` |
| Error | Consumer `{Consumer}` set `{MessageId}` aside as dead: `{Reason}` |
| Information | Notification skipped `{Channel}` `{Reason}`; message `{MessageId}` `{Status}` (recipient masked) |
| Warning | Notification channel `{Channel}` breaker open; messages wait |
| Warning | Live update dropped `{Kind}` `{Reason}`; resync sent |
| Warning | Backplane `None`: live updates reach this copy only |

Tickets codes and contact details are masked by the existing masking and by `ContactMask`; a log scan test over a full
purchase-to-confirmation run asserts none appears (FR-1221).

## Traces

Spans: `messaging.relay.publish` (per row; link to the request trace by `traceparent` stored with `correlationId`),
`messaging.consume` (per delivery), `notifications.send` (per message). The `traceparent` rides in the AMQP headers and in the
outbox row's correlation, so a purchase and its confirmation show in one trace.

## Health (`/health/ready`, tag `ready`; detailed output only for internal callers, `OBS-04`)

| Check name | Healthy | `Degraded` | Never `Unhealthy` |
|---|---|---|---|
| `messaging` | broker reachable, oldest unpublished row younger than `LagWarnSeconds` | broker unreachable or breaker open, or relay lag over the limit | yes |
| `notifications` | every channel's breaker closed | a breaker open | yes |
| `live` | backplane reachable (or `None`) | backplane unreachable | yes |

A check is registered only for a switched-on capability, so with everything off the readiness output is unchanged (SC-1208).
Liveness is unchanged.
