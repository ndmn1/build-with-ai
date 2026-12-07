# Operations: events (messaging)

For the person who runs the service. Feature 012 added domain events: a paid order, a cancellation, a refund, an expiry, an admitted ticket
and a changed event are written to the `outbox_messages` table in the same transaction as the change, and a relay publishes them to a
broker. Notifications and live updates are consumers of these events. The design is in
[ADR 0026](../adr/0026-domain-events-through-an-entity-raised-outbox.md) and [ADR 0029](../adr/0029-an-operations-tool-for-dead-events.md).
Settings are in the README [Messaging](../../README.md#events-notifications-and-live-updates-feature-012) tables.

## Switches

| Setting | Effect |
|---|---|
| `Messaging:Enabled` (default `false`) | Master switch. Off: no outbox row, no relay, no consumer, no new readiness check; the service behaves exactly as before. |
| `Messaging:Provider` | `RabbitMq` (default; the deployed choice) or `Memory` (one copy only, logged at start; restarts still lose nothing because the outbox is in the database). |
| `Messaging:WorkersEnabled` (default `true`) | `false` makes this copy API-only: no relay, no consumers, no dispatcher. One log line says so. Use it for a copy that must not do background work. |
| `Notifications:Enabled`, `Live:Enabled` | Need `Messaging:Enabled`, or startup fails naming both keys. See [notifications](notifications.md) and [live updates](../live-updates.md). |

Changes apply on restart. The RabbitMQ connection string (`Messaging:RabbitMq:ConnectionString`) is a [secret](secrets.md).

## What runs on every copy

- **Outbox relay** (`OutboxRelayService`): every `Messaging:Outbox:PollIntervalMilliseconds` (500) it claims up to `BatchSize` (100) unpublished
  rows, publishes each with a broker confirm and sets `published_at`. Two copies never publish the same row at the same time. A publish failure
  releases the claim and opens a breaker; the rows wait.
- **Consumers** (`notifications`, `live-updates`): each delivery runs once per message, recorded in `consumed_messages` in the same transaction as
  its effect. A failure retries after `RetryBaseSeconds x 2^(attempt-1)` up to `RetryMaxSeconds`, at most `MaxAttempts` times, then the event
  becomes a dead event.
- **Purge job** `messaging-purge` (the [jobs](jobs.md) framework, interval 900 s): published outbox rows after `Outbox:RetentionDays` (7),
  consumed records after `Consumers:ConsumedRetentionDays` (14), dead events after `Consumers:DeadRetentionDays` (90), finished notification
  records after `Notifications:RecordRetentionDays` (30). An unpublished outbox row is never purged, and an outbox row with a dead-event row is kept.

## Outbox lag and readiness

`/health/ready` shows a `messaging` check when messaging is on. It is `Degraded`, never `Unhealthy`, when the broker is unreachable, the relay
breaker is open, or the oldest unpublished row is older than `Messaging:Outbox:LagWarnSeconds` (60). Business requests keep working while it is
degraded; events wait in the outbox and drain in order of creation when the broker returns.

| Metric (meter `Acme.Ticketing.Messaging`) | Watch for |
|---|---|
| `messaging.outbox.pending`, `messaging.outbox.oldest_age` | growing while the broker is up: the relay is stuck or too slow |
| `messaging.events.publish_failures` (tag `reason`) | `breaker-open`, `timeout`, `refused`, `connection` |
| `messaging.consumer.deliveries` (tags `consumer`, `outcome`) | `retried` and `dead` outcomes |
| `messaging.dead.count` (tag `consumer`) | any value above zero needs a person |

Suggested alerts: oldest age above `LagWarnSeconds` for five minutes; dead count above zero; `publish_failures` rising for ten minutes.
Tags never hold an organizer, user, order or recipient.

## Dead events and replay: `ticketing-ops`

An event that fails all its attempts is set aside as a dead event with a reason (`attempts-exhausted`, `unsupported-version`,
`tenant-mismatch`, or the consumer's own). The tool is in the container image under `/app/ops/` and in the solution
(`backend/src/Acme.Ticketing.Operations`). It reads the same `Database` settings and secret as the service, needs no broker, SMTP or Redis setting, and
starts no host: nothing in it runs a worker, a migration or a job.

```bash
# from a deployed image (chiseled, no shell)
docker run --rm -e Database__ConnectionString=... --entrypoint /app/ops/ticketing-ops <image> events dead list --consumer notifications

# from a checkout
dotnet run --project backend/src/Acme.Ticketing.Operations -- events dead list
```

| Command | Effect |
|---|---|
| `events dead list [--tenant <id>] [--consumer <name>] [--type <type>] [--limit <n>]` | newest first, default 50, at most 1 000 |
| `events dead show <id>` | one row and the outbox payload (identifiers and counts only) |
| `events dead replay <id>` or `--all [--tenant <id>] [--consumer <name>] [--yes]` | marks rows for replay; a running copy republishes to that consumer alone within seconds and sets `replayed_at` |
| `events dead remove <id>` or `--older-than <days>` | deletes the dead-event row; refuses a row with a pending replay |
| `events outbox stats` | unpublished count, oldest age, published count within retention |

Add `--json` for JSON rows. Exit codes: 0 done, 1 usage or validation, 2 database unreachable, 3 nothing matched. Output shows each row's organizer ID
and never a name, email, phone or ticket code; each write logs the operator's OS user and the command. `replay --all` asks for confirmation unless
`--yes` is given and refuses to run without `--tenant` or `--consumer` when more than 100 rows would match.

Runbook: (1) `events dead list`; (2) `show` the oldest and read its reason; (3) fix the cause (provider outage over, bad template, a code fix deployed);
(4) `replay` one row, check it was handled, then `replay --all --consumer <name>`; (5) `remove` rows that should not be replayed. Replaying before the cause is
fixed only returns the event to the list. Needs the service running: replay is published by the relay of any running copy.

## RabbitMQ topology and sizing notes (`OPS-01`)

The service declares everything it needs at start, so a new broker needs only a user and a virtual host.

- Exchange `acme.events` (topic, durable) with the event type as routing key; exchange `acme.retry` for delay tiers.
- One durable **quorum** queue per consumer: `acme.q.notifications` and `acme.q.live-updates`, bound by routing key.
- Retry tier queues `acme.q.<consumer>.retry.<n>s` with a queue-level TTL of `n` seconds that dead-letter back to the consumer's queue. The tier name
  holds the delay, so a changed `RetryBaseSeconds` declares new queues and leaves the old ones to drain. Tiers exist for the doubling steps up to `RetryMaxSeconds`.
- Publisher confirms on, persistent messages, manual acknowledgements, prefetch `Messaging:RabbitMq:Prefetch` (16), automatic connection recovery.
- Size for at least three nodes in production (quorum queues need a majority), disk for the largest backlog you accept during an outage (a message is a few
  hundred bytes; the outbox, not the broker, is the long-term buffer), and a memory alarm well above the working set. These are guidance for the person who
  deploys: a deployed environment is a Phase 3 item and none has been exercised yet.
- Messages carry identifiers and counts only, so a broker snapshot or log holds no personal data.
- Deployed brokers use TLS (`amqps://`) and a user limited to its virtual host.

## Local

`docker compose --profile messaging up -d` starts RabbitMQ (management UI on `localhost:15672`) and Mailpit, then set the switches as in `.env.example`.
Without Docker, `Messaging:Provider=Memory` runs the same code in-process.
