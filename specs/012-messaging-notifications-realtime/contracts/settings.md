# Contract: Settings

Three new sections and one job entry. Bound to typed options, validated at start with the key named (`CB-04`, FR-1236).
While a section's `Enabled` is false, nothing else in it is validated or required. Environment form: `Messaging__Enabled=true`.
Changes apply on restart. Defaults are in `appsettings.json` (secrets never are).

## `Messaging` (events, INT-02)

| Key | Default | Rule |
|---|---|---|
| `Messaging:Enabled` | `false` | master switch for events |
| `Messaging:Provider` | `RabbitMq` | `RabbitMq` or `Memory` (single copy; logged at start) |
| `Messaging:WorkersEnabled` | `true` | `false`: this copy runs only the API (no relay, no consumers, no dispatcher); one log line |
| `Messaging:RabbitMq:ConnectionString` | – | **secret**; required when provider is `RabbitMq`; `amqp://user:pass@host:5672/vhost` |
| `Messaging:RabbitMq:Prefetch` | 16 | 1–500 |
| `Messaging:RabbitMq:PublishTimeoutMilliseconds` | 5000 | 100–60 000 |
| `Messaging:Outbox:PollIntervalMilliseconds` | 500 | 100–60 000 |
| `Messaging:Outbox:BatchSize` | 100 | 1–1 000 |
| `Messaging:Outbox:ClaimSeconds` | 60 | 10–600, and greater than the publish timeout in seconds |
| `Messaging:Outbox:BreakerFailures` | 5 | 1–100 |
| `Messaging:Outbox:BreakerOpenSeconds` | 15 | 1–600 |
| `Messaging:Outbox:LagWarnSeconds` | 60 | 5–86 400; readiness `Degraded` when the oldest unpublished row is older |
| `Messaging:Outbox:RetentionDays` | 7 | 1–365; only published rows are purged |
| `Messaging:Consumers:MaxAttempts` | 5 | 1–20 |
| `Messaging:Consumers:RetryBaseSeconds` | 10 | 1–3 600 |
| `Messaging:Consumers:RetryMaxSeconds` | 600 | at least the base, at most 86 400; tier queues are made for the doubling steps up to it |
| `Messaging:Consumers:ConsumedRetentionDays` | 14 | at least `Outbox:RetentionDays`, at most 365 |
| `Messaging:Consumers:DeadRetentionDays` | 90 | 1–3 650 |

Startup errors: `Messaging:Enabled` with provider `RabbitMq` and no connection string; any value out of range.

## `Notifications` (INT-06)

| Key | Default | Rule |
|---|---|---|
| `Notifications:Enabled` | `false` | needs `Messaging:Enabled`, else startup error naming both keys |
| `Notifications:TemplatesPath` | `templates` | directory; built-in defaults when a file is missing |
| `Notifications:DefaultLanguage` | `en` | must be a shipped language |
| `Notifications:MaxAttempts` | 6 | 1–20 |
| `Notifications:RetryBaseSeconds` | 30 | 1–3 600 |
| `Notifications:RetryMaxSeconds` | 3600 | at least the base, at most 86 400 |
| `Notifications:MessageTtlHours` | 24 | 1–168 |
| `Notifications:PollIntervalMilliseconds` | 1000 | 100–60 000 |
| `Notifications:DispatchBatchSize` | 50 | 1–500 |
| `Notifications:Concurrency` | 8 | 1–64 |
| `Notifications:ClaimSeconds` | 120 | greater than `SendTimeoutSeconds`, at most 900 |
| `Notifications:SendTimeoutSeconds` | 30 | 1–120 |
| `Notifications:BreakerFailures` | 5 | 1–100 |
| `Notifications:BreakerOpenSeconds` | 30 | 1–600 |
| `Notifications:DailyCapPerOrganizer` | 1000 | 1–1 000 000; UTC day |
| `Notifications:MaxTicketsListed` | 20 | 1–200 |
| `Notifications:RecordRetentionDays` | 30 | 1–365 |
| `Notifications:TestMessagesPerMinute` | 5 | 1–60; the `notification-test` rate-limit policy |
| `Notifications:Email:Provider` | `Smtp` | `Smtp` or `Recording` |
| `Notifications:Email:FromAddress` | – | required and valid when notifications are on (the verified sender identity) |
| `Notifications:Email:Smtp:Host` / `Port` | – / 587 | required for `Smtp`; port 1–65 535 |
| `Notifications:Email:Smtp:Security` | `StartTls` | `None` (Mailpit locally only), `StartTls`, `Tls`; `None` outside Development is a startup error |
| `Notifications:Email:Smtp:Username` | – | optional |
| `Notifications:Email:Smtp:Password` | – | **secret**; required when `Username` is set |
| `Notifications:Sms:Provider` | `Recording` | `Sns` or `Recording` |
| `Notifications:Sms:Sns:Region` | – | required for `Sns`; credentials from the default AWS chain (Secrets Manager or role when deployed) |
| `Notifications:Sms:Sns:ServiceUrl` | – | optional emulator URL for Development |

## `Live` (INT-07)

| Key | Default | Rule |
|---|---|---|
| `Live:Enabled` | `false` | needs `Messaging:Enabled` |
| `Live:Backplane:Provider` | `None` | `Redis` or `None` (single copy; warning at start) |
| `Live:Backplane:ConnectionString` | – | **secret**; required for `Redis`; channel prefix fixed `acme-live`; shares no key or setting with `Cache:*` |
| `Live:AllowQueryStringToken` | `false` | accept `access_token` in the query (browser WebSocket); off outside the direct-browser case |
| `Live:MaxConnectionsPerUser` | 5 | 1–100, per copy |
| `Live:MaxConnectionsPerOrganizer` | 200 | 1–10 000, per copy, at least the per-user limit |
| `Live:MaxUpdateBytes` | 4096 | 256–65 536 |
| `Live:MaxUpdatesPerSecondPerSubscriber` | 4 | 1–50; the coalescing window is `1000 / value` ms |
| `Live:SendTimeoutMilliseconds` | 2000 | 100–60 000 |
| `Live:KeepAliveSeconds` | 15 | 1–120 |
| `Live:ClientTimeoutSeconds` | 45 | at least twice the keep-alive, at most 600 |
| `Live:BufferBytes` | 65 536 | 4 096–1 048 576 (hub application and transport buffers) |

## `Jobs:MessagingPurge` (R120)

| Key | Default | Rule |
|---|---|---|
| `Jobs:MessagingPurge:Enabled` | `true` | the job exists only when `Messaging:Enabled` |
| `Jobs:MessagingPurge:IntervalSeconds` | 900 | 5–86 400 |
| `Jobs:MessagingPurge:BatchSize` | 5000 | 1–100 000 |

## Secrets (SEC-04)

`Messaging:RabbitMq:ConnectionString`, `Notifications:Email:Smtp:Password` and `Live:Backplane:ConnectionString` join the secret
settings in `docs/operations/secrets.md` and the startup check that refuses them in a committed file. They are read from user
secrets or `.env` locally and a secret store when deployed, are never logged (the options are logged without them) and never
appear in an error message. A test per secret asserts that a startup failure message does not contain its value.

## Cross-section rules (all in one validator, FR-1230)

1. `Notifications:Enabled` or `Live:Enabled` true with `Messaging:Enabled` false → error.
2. `Messaging:Consumers:ConsumedRetentionDays` < `Messaging:Outbox:RetentionDays` → error.
3. `Notifications:ClaimSeconds` ≤ `Notifications:SendTimeoutSeconds` → error.
4. `Messaging:Outbox:ClaimSeconds` ≤ publish timeout → error.
5. `Messaging:WorkersEnabled=false` with notifications on is allowed (an API-only copy); the log says the copy sends nothing.
