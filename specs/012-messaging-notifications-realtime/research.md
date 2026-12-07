# Research: Domain Events, Notifications and Live Updates

Decisions for feature 012. Numbering continues from feature 011 (R97–R112). Each entry gives the decision, why, and what was
rejected. Spec requirement IDs are in the headings. Package versions were looked up on NuGet on 2026-12-06; task T001 re-checks
them before they are pinned.

---

## R113. Where events are raised: in the entities, written by a save interceptor (FR-1201, FR-1210)

**Decision.** The four entities that change state for the seven events (`Order`, `CheckIn`, `Event`, `TicketType`) raise domain
events in their own methods, exactly where they already add audit entries. A new Domain interface `IRaisesDomainEvents`
mirrors `IRecordsAuditEvents` (feature 004 R64): it exposes the pending events and a clear method, implemented explicitly so
nothing is mapped or serialized. A new `OutboxInterceptor` (Infrastructure, registered after the audit interceptor) runs in
`SavingChanges`: for every tracked entity with pending events it adds one `outbox_messages` row to the same context, then
clears the pending list. The row is saved by the same `SaveChanges` and therefore the same transaction as the change.

| Event | Raised by | Not raised when |
|---|---|---|
| `ticket.purchased` | `Order.Place` | the request is a replay (the method is not reached) or validation fails |
| `order.paid` | `Order.CompletePayment` | payment declined, unknown or reversed |
| `order.cancelled` | `Order.Cancel` | the order was already cancelled (the method refuses) |
| `order.refunded` | `Order.CompleteRefund` | refund failed or unknown |
| `order.expired` | `Order.Expire` and `ExpireIfDue` | the order is not due or already expired |
| `checkin.admitted` | the admit factory on `CheckIn` | the scan is refused (no row is created) |
| `event.changed` | `Event.Update` and `TicketType.Update` | no tracked value changed |

`event.changed` carries a list of change kinds (`title`, `dates`, `status`, `venue`, `price`, `capacity`) computed in the entity
by comparing old and new values, so an update that changes nothing raises nothing. The actor (`userId`) and the correlation ID
are read by the interceptor from `ICurrentUser` and `ICorrelationContext`, never from the request body.

When `Messaging:Enabled` is false the interceptor only clears the pending list: no row, no read, no new table touched
(FR-1231). Settlement jobs and the expiry job use the same entity methods, so a job-made change raises the same event with the
job's correlation ID.

**Why.** A save interceptor is the only place that sees every change exactly once and shares its transaction, whatever service,
job or repository made it. Putting the raising inside entity methods means a state that is already reached cannot raise again,
which is FR-1210 for free, and no service needs a new line (the services stay as they are, so the feature 011 write-path
allow-list test and the existing unit tests keep passing).

**Rejected.** (a) Services call `IEventPublisher.Add(...)` before `SaveChanges`: every write path (request, job, settlement) must
remember to do it, and "already in state" has to be re-checked in each. (b) Publish after commit from the service: a crash
between commit and publish loses the event (FR-1203). (c) Change data capture on the tables: ties events to column shapes and
cannot name the actor or the change kind. (d) MediatR-style in-process dispatch: not durable, and ADR 0003 chose no mediator.

---

## R114. The outbox table and its relay (FR-1202, FR-1203, FR-1207, FR-1232)

**Decision.** Table `outbox_messages` (data-model.md). A hosted service `OutboxRelayService` runs on every copy, wakes every
`Messaging:Outbox:PollIntervalMilliseconds` (default 500), and:

1. selects up to `BatchSize` (default 100) ids of unpublished rows that nobody holds (`published_at is null` and
   `claimed_until` null or past), oldest id first (the id is a UUID v7, so id order is time order);
2. claims each with a conditional `ExecuteUpdate` (`where id = x and claim is free`, set `claimed_by`, `claimed_until = now +
   ClaimSeconds`), keeping only rows where one row was changed. Two copies never publish the same row at the same time, and the
   claim uses no provider-specific SQL (D01);
3. publishes each claimed row through `IMessagePublisher` with a confirm and a timeout, then sets `published_at`;
4. on a publish failure releases the claim, counts `attempts`, and backs off the whole loop (1 s doubling to 30 s) behind a
   circuit breaker. Nothing is lost: the row stays unpublished.

A relay crash between publish and `published_at` publishes the row again after the claim expires: delivery is at least once
(FR-1203), and consumers cope (R117). The relay reads the table across organizers, so it ignores only the named `Tenant` query
filter and selects what it needs, the same exception `EfJobWorkSource` already has (feature 005 R70; Complexity Tracking).

Polling at 500 ms costs one indexed query per copy per interval on a partial index over unpublished rows, and bounds the
hand-off delay, which fits SC-1206 (3 s). A post-commit nudge would shave under half a second but needs a hook in
`UnitOfWork` after commit; it is left as an extension point, not built.

**Rejected.** `SELECT … FOR UPDATE SKIP LOCKED` (Postgres only, and holds a transaction open during a network publish);
LISTEN/NOTIFY (provider-specific, not durable); one lease for the whole relay like the jobs (one relaying copy at a time lowers
throughput and adds a failover delay of a lease period).

---

## R115. Transport: RabbitMQ behind two Application interfaces, and a Memory provider (INT-02, B02)

**Decision.** Application defines `IMessagePublisher` (publish one envelope, confirmed, optionally aimed at one consumer) and
`IMessageSubscriber` (start consuming for a named consumer, giving each delivery to a handler that returns `Ack`,
`Retry(delay)` or `Dead(reason)`). Infrastructure has two implementations chosen by `Messaging:Provider`:

- **`RabbitMq`** (default when enabled), `RabbitMQ.Client` 7.3.0, referenced only by Infrastructure, with an architecture test.
  One topic exchange `acme.events` (durable). One durable quorum queue per consumer (`acme.q.notifications`,
  `acme.q.live-updates`), each bound by routing key (the event type). Publisher confirms on; messages persistent; manual acks;
  prefetch from settings; automatic connection recovery.
- **`Memory`**: an in-process bus with the same contract and the same retry and dead rules, for local runs without Docker and
  for fast tests. Single copy only (logged at start). Because the outbox is in the database, restarts still lose nothing.

Retries use **delay tiers**, not a sleeping consumer: per consumer, a queue `acme.q.<consumer>.retry.<n>s` with a queue-level TTL
of `n` seconds and a dead-letter exchange that routes back to the consumer's own queue. The tier name includes the delay, so a
changed setting declares a new queue instead of failing on a changed argument. A failing delivery is acknowledged and
republished to the nearest tier with `x-attempt + 1`; a slow retry never holds up other messages (FR-1206).

**Why.** B02 and the constitution name RabbitMQ with a local container, a dead-letter place and an interface so SQS/SNS can
replace it. The two interfaces are small enough that an SQS adapter later needs no change in Application. The Memory provider
mirrors what feature 011 did for the cache and keeps `dotnet test` free of a broker for most tests (the RabbitMQ provider has its own
Testcontainers tests).

**Rejected.** MassTransit (commercial licence from v9, large surface for two consumers); Wolverine and NServiceBus
(framework-level opinions about handlers and saga storage); a database-only queue (no broker, fails the B02 and INT-02
wording); per-message TTL in one retry queue (head-of-line blocking); a sleeping consumer (blocks every organizer behind it).

---

## R116. Envelope, versions and routing (FR-1204)

**Decision.** One envelope, JSON (System.Text.Json, camelCase), with the AMQP properties mirroring the fields so a broker tool
shows them:

`messageId` (the outbox id, UUID v7), `correlationId`, `type` (`order.paid`), `version` (integer, starts at 1), `occurredAt`
(UTC, microseconds), `tenantId`, `data` (type-specific, contracts/events.md). Headers: `x-attempt`, `x-target-consumer`
(replay only). The routing key is the type. `data` holds identifiers and counts only: no names, no email or phone, no ticket
code, no payment detail, no money amounts (FR-1204). The consumer resolves anything else from the database in its own tenant
scope.

Each consumer has a registry `(type, version) → reader`. A version above the highest known goes to `Dead` with reason
`unsupported-version` immediately (retrying cannot help); lower versions are read by their own reader, so an older event still
waiting after a deploy is understood.

**Why.** Identifiers only keeps personal data out of the broker, its logs and its queues, which matters for `SEC02`
(financial / regulated). Reading current state at processing time also makes consumers order-independent (R118).

---

## R117. The consumer runner: one idempotency rule for every consumer (FR-1205)

**Decision.** `ConsumerRunner` (Application) wraps every consumer. For one delivery it:

1. checks the organizer is active (`IOrganizerDirectory`); a suspended or missing organizer is acknowledged and counted as
   `skipped` (spec edge case);
2. checks that an `outbox_messages` row with this `messageId` exists **for the envelope's tenant**, read through the tenant
   filter inside a tenant scope built from the envelope. A message whose tenant does not match its stored row is `Dead` with
   reason `tenant-mismatch`. This is how FR-1207 holds ("never from message content alone"): the content names a tenant, the
   database confirms it;
3. opens a transaction and inserts `consumed_messages (consumer, message_id)`. A unique violation means "already handled": it
   rolls back, acknowledges, and counts `duplicate`. Two copies handling the same message at the same moment both reach the
   insert; PostgreSQL makes the second wait for the first, then fail, so exactly one runs the effect;
4. runs the consumer's effect in the same transaction and commits. The record and the effect commit together or neither does.

A consumer failure rolls the transaction back (no record, so a retry is allowed). The runner then returns `Retry(delay)` while
`x-attempt < Messaging:Consumers:MaxAttempts` (default 5, delay `RetryBaseSeconds × 2^(attempt-1)` capped at `RetryMaxSeconds`,
default 10 s to 600 s), else `Dead`. A cancellation caused by shutdown is neither: the delivery is left unacknowledged and the
broker redelivers it.

The live-update consumer's effect is a push, which cannot join a transaction. It records `consumed_messages` first, commits,
then pushes; a crash between the two loses one live update, which is acceptable because live updates are best effort and a
client can reload (FR-1227). The notification consumer's effects are all database rows, so it is exactly once.

**Rejected.** An in-memory "seen" set (lost on restart, unknown to other copies); a Redis `SET NX` marker (feature 011's
Redis is a cache with eviction, and a marker could silently disappear); relying on broker de-duplication (RabbitMQ has none).

---

## R118. Order of delivery (FR-1208)

**Decision.** Consumers give the same result when events arrive out of order, so ordering is not enforced. Every consumer reads
current state at processing time instead of trusting the event for figures: live updates carry freshly read sold, held,
available and attendance counts and an `asOf` time, and the screen ignores an update older than the one it shows; the
notification text comes from the order as it is; the sold-out check compares current availability (R122). The event states
what happened and which rows to look at.

**Why.** The two ways to enforce order (single active consumer per queue, or a consistent-hash exchange keyed by order) either
serialize all organizers behind one consumer or need a broker plugin, and neither survives the Memory provider unchanged. The
spec allows either approach.

**Residual.** Two copies can notify "refunded" before "paid" for one order. Each message is true when sent. Recorded in R140.

---

## R119. Dead events, replay and the operations tool (FR-1206, FR-1209)

**Decision.** A `Dead` result writes a `dead_events` row (consumer, message ID, type, tenant, reason, attempts, time) in its own
short transaction and acknowledges the delivery. The payload is not copied: the outbox row stays, and the purge job never
removes an outbox row that has a dead-event row. Dead events are tenant-owned, so an organizer's own failed messages remain
visible to them through notification records (Story 4); the dead-event table itself is operator-only.

A new console project `Acme.Ticketing.Operations` (assembly `ticketing-ops`) gives operators:

```text
ticketing-ops events dead list   [--tenant <id>] [--consumer <name>] [--type <type>] [--limit n]
ticketing-ops events dead show   <id>
ticketing-ops events dead replay <id> | --all [--tenant <id>] [--consumer <name>]
ticketing-ops events dead remove <id> | --older-than <days>
```

It reads and writes only the database. `replay` sets `replay_requested_at`; the relay of any running copy notices the row on its
next poll, republishes the stored payload aimed at that consumer alone (`x-target-consumer`, attempt reset to 1), and sets
`replayed_at`. This keeps broker credentials out of the tool, works for both providers, and lets the service do all publishing.
The tool builds the Application and Infrastructure service providers but never starts a host, so no worker, migration or job
runs from it. The cross-organizer read is the tool's purpose and is documented as an operator action (Complexity Tracking).
Documentation: `docs/operations/messaging.md`; no new API endpoint (clarification of 2026-12-06).

**Rejected.** An admin endpoint (the clarification excludes it); reading the RabbitMQ dead-letter queue through the management
API (couples the tool to the broker and misses the Memory provider); replaying from the tool directly (needs broker secrets on
every operator machine).

---

## R120. Retention and one purge job (FR-1209)

**Decision.** One new job `messaging-purge` on the feature 005 job framework (lease, run retry, batch, metrics), registered only
when `Messaging:Enabled`. Each run deletes, in batches and in this order: published outbox rows older than
`Messaging:Outbox:RetentionDays` (default 7) that have no dead-event row; `consumed_messages` older than
`Messaging:Consumers:ConsumedRetentionDays` (default 14, which must exceed the longest possible redelivery window: startup rule
`ConsumedRetentionDays ≥ OutboxRetentionDays`); dead events older than `DeadRetentionDays` (default 90); finished notification
records older than `Notifications:RecordRetentionDays` (default 30) and daily counters older than 40 days. `JobsOptions` gains
`MessagingPurge` (interval 900 s, batch 5 000), validated like the others.

An unpublished outbox row is never purged, whatever its age: a long broker outage must not lose events.

---

## R121. Notification planning: who gets what (FR-1211, FR-1212, FR-1219)

**Decision.** `NotificationConsumer` (name `notifications`, bound to `order.paid`, `order.cancelled`, `order.refunded`,
`order.expired`, `event.changed`) only **plans**: it creates `notification_messages` rows in status `queued`, in the same
transaction as its `consumed_messages` row. It sends nothing. Planning rules, applied inside the organizer's tenant scope:

- **Attendee confirmation**: for `order.paid` only. One row per channel the organizer enabled for attendees. The email row exists
  when the order has a valid `BuyerEmail`. The SMS row would need a buyer phone, which no order stores today (spec Assumptions),
  so it is recorded as `skipped` with reason `no-contact` until a phone exists. The seam is `IAttendeeContactReader`, whose phone
  is `null` now.
- **Organizer alerts**: for each `alert_preferences` subscription of the event's kind and channel where the user has an
  address for that channel. For `event.changed` the subscription's change kinds must overlap the event's kinds, and the user
  named in the event's `userId` is excluded. A user with no subscription gets nothing.
- **Sold-out**: R122.
- **Skips** (FR-1219): channel off, no contact detail, organizer suspended, notifications switched off for the organizer, data
  erased. Each becomes a `skipped` row with a reason code from a fixed list, a log line, and a counter; nothing throws.
- **Daily cap**: R127.

The recipient is stored as a reference (attendee: the order ID; user: the user ID) plus a masked display value, not as a copy
of the address. The address is read when sending (R123), so an erased order or a changed preference is honored, and no second
copy of personal data sits in the messages table.

Alert kinds a user can choose: `order-paid`, `order-cancelled`, `order-refunded`, `order-expired`, `event-changed`, `sold-out`.
`ticket.purchased` and `checkin.admitted` are events for live updates and other consumers; they never produce a message.

---

## R122. Sold-out derivation (clarification of 2026-12-06)

**Decision.** For `order.paid`, after planning the attendee and alert rows, the consumer reads current availability of each
ticket type in the order (the same live figures the API shows). For a ticket type at zero it tries to insert
`sold_out_marks (tenant_id, ticket_type_id)`; only the call that inserts the row plans the `sold-out` alerts, with dedupe key
`sold-out:<ticketTypeId>`. The mark is deleted by the same consumer when it handles `order.cancelled`, `order.refunded`,
`order.expired` or an `event.changed` with `capacity` and finds availability above zero, which starts a new sold-out state.
A repeated `order.paid` is dropped earlier by `consumed_messages`; a later paid order cannot find the count at zero with the
mark absent, because the mark is only absent after a reset.

**Residual.** The availability is read when the consumer runs, not when the order was paid. A refund processed in between can
hide a sold-out moment. Rare and harmless; recorded in R140.

---

## R123. Dispatch: claim, send, retry, and what an outage does (FR-1215, FR-1216, FR-1217, SC-1204)

**Decision.** `NotificationDispatchService` (hosted, every copy) polls `notification_messages` every
`PollIntervalMilliseconds` (default 1000) for rows in `queued` or `retrying` with `next_attempt_at <= now` and a free claim, and
claims them with the same conditional-update technique as the outbox. Per message, in the organizer's tenant scope:
organizer active and notifications on → load settings → resolve the recipient's address (R121) → render the template (R125) →
`INotificationSender.SendAsync` under `SendTimeoutSeconds` (default 30) → record the outcome.

| Sender result | Message state | Counts as an attempt |
|---|---|---|
| `Sent` | `sent`, `sent_at` | yes |
| `Transient` (timeout, 4xx that may pass, provider throttling) | `retrying`, `next_attempt_at = now + 30 s × 2^n` capped at 1 h, ±20 % jitter | yes, unless the breaker is open |
| `Permanent` (invalid address or number, sender refused) | `failed` at once, reason code | yes, no retry (FR-1216) |
| attempts reach `MaxAttempts` (default 6) or `expires_at` (created + `MessageTtlHours`, default 24) passes | `failed`, reason `attempts-exhausted` or `expired` | – |

**An outage must not burn retries.** Each channel has a circuit breaker (the feature 011 `CircuitBreaker`, moved to
`Infrastructure/Resilience` with no behavior change). After `Notifications:BreakerFailures` (default 5) consecutive transient
failures the channel opens for `BreakerOpenSeconds` (default 30); while open the dispatcher does not claim that channel's rows
and does not increase attempts, then lets one probe through. A one-hour outage therefore leaves every message `queued` or
`retrying` and unharmed, and after recovery they drain at `Concurrency` (default 8) in batches of `DispatchBatchSize` (default 50),
which meets SC-1204 (all delivered within 15 minutes of the provider returning, for the volumes in SC-1201's order of magnitude).
`MessageTtlHours` bounds how long a message may wait.

**Exactly once at the provider.** Rows are unique per `(tenant, event message, dedupe key)`, so planning twice creates one row.
A row is claimed with a time-limited claim, so only one copy sends it. The one window left is a crash after the provider accepted
the message and before the row says `sent`: the claim expires and the message is sent again. The sender passes the message ID as
the provider's own reference (SMTP `Message-ID`, SNS message attribute), so a provider or mailbox that de-duplicates will drop
the second copy. This is the narrowest guarantee that does not need a provider-side idempotency API (SMTP and SNS SMS have
none), and it is stated in the ADR, not hidden (R140).

The request path never reaches any of this: the sender is called only from this service (FR-1215).

---

## R124. Channels and providers (FR-1213, INT-06, B06, B08)

**Decision.** `INotificationSender` in Application, one implementation per channel, registered as a collection; the dispatcher
picks the sender whose `Channel` matches the row. `ChannelId` is a small value (`email`, `sms`) rather than a closed enum, and
alert preferences are validated against the registered senders, so a third channel is a new sender plus templates, with no
change in business code (FR-1213; a unit test registers a fake third sender to prove it).

| Channel | Provider setting | Implementations |
|---|---|---|
| Email | `Notifications:Email:Provider` | `Smtp` (MailKit 4.18.2, STARTTLS or TLS, user and password secret; works with Mailpit locally and with SES's SMTP interface deployed); `Recording` (in-memory and logged, for tests) |
| SMS | `Notifications:Sms:Provider` | `Sns` (AWS SNS `Publish` to a phone number, `AWSSDK.SimpleNotificationService` 4.1.0.3, SDK only in Infrastructure, default AWS credential chain); `Recording` (default locally: no real SMS is needed to complete this feature) |

Both real providers sit behind the sender interface, are wrapped by the per-channel breaker, have explicit timeouts, and map
provider errors to the three results above. A fake of the AWS client and an in-test SMTP server (Mailpit container) prove the
mapping. The SNS provider is verified against a fake client in this feature, not against AWS; the compliance report says so.
Local default: email to Mailpit, SMS to `Recording`.

**Rejected.** The built-in `SmtpClient` (documented as not recommended); a vendor-specific email API (locks the first release
to one account); Twilio or another SMS vendor (B08 says AWS-compatible); building an HTTP SMS contract of our own (feature 004
did that for payments because the sandbox had one; there is no equivalent here).

---

## R125. Templates outside the code (FR-1214)

**Decision.** Files, not code or database rows. Root `Notifications:TemplatesPath` (default `templates/` next to the app, copied
into the image). Lookup for one `(kind, channel)`: `organizers/<tenantId>/<language>/…`, then `<language>/…`, then `en/…`, then
a built-in embedded default, so a missing file never fails a send (the "safe default"). Names: email
`<kind>.email.subject.txt`, `<kind>.email.txt` and optional `<kind>.email.html`; SMS `<kind>.sms.txt`. `<kind>` is `order-paid`
(attendee confirmation), `alert-order-paid`, `alert-order-refunded`, `alert-order-cancelled`, `alert-order-expired`,
`alert-event-changed`, `alert-sold-out` and `test`.

A small renderer substitutes `{{name}}` placeholders from a fixed list per kind. It has no logic, loops or includes, so a
template cannot run code or read what it was not given. Values are escaped for the target (HTML-escaped in `.html`, control
characters and line breaks stripped from the subject and from SMS, SMS cut to a length limit). The ticket list is built in code
as one `{{tickets}}` value, capped at `MaxTicketsListed` (default 20) with "and N more" (spec edge case on large orders). Dates
are formatted in the event's time zone (existing `ITimeZoneCatalog`). The ticket code appears only in `order-paid` for the attendee
(FR-1221). The organizer's language comes from its settings; shipped languages are listed in the settings validator. Only `en`
ships in this release.

Per-organizer files are the operator-managed way to set per-organizer text; an organizer-facing editor is out of scope.

**Rejected.** A template engine package (Scriban, Fluid, Razor: a larger surface than needed and a template-injection risk);
templates in the database (needs an editor that is out of scope, and is harder to review).

---

## R126. Per-organizer settings, alert preferences and their API (FR-1218, FR-1220)

**Decision.** Two aggregates, both tenant-owned, both derived from the shared `Entity` base (UUID v7, stamps, concurrency token):
`NotificationSettings` (one per organizer) and `AlertPreference` (one per organizer and user, with its subscriptions as an owned
collection). Users live in the identity provider, not in this service, so a preference is keyed by the user's identifier claim
(`sub`), which is what `ICurrentUser.UserId` and the event's `userId` hold. An administrator learns user IDs from the identity
provider; a list endpoint shows the users who already have preferences.

Endpoints in [contracts/notifications-api.md](contracts/notifications-api.md), all under `/api/v1`, all with the data + meta
envelope, ProblemDetails, FluentValidation and body-version concurrency (ADR 0004):

- `GET` and `PUT /notification-settings` (a singleton per organizer; defaults are returned when nothing is stored).
- `GET /alert-preferences`, `GET`, `PUT` and `DELETE /alert-preferences/{userId}`.
- `POST /notification-messages` (sends a **test** message to one channel and address; 202), `GET /notification-messages`
  (offset page, allow-listed filters and sorts), `GET /notification-messages/{id}`, `POST /notification-messages/{id}/retries`
  (202; 409 unless the message is `failed`).

New permissions `notifications:read` and `notifications:manage`, both held only by `organizer-admin`. FR-1218 says message
records are readable by administrators only; the Assumptions line "the event manager can read recent results" contradicts it.
The requirement wins, and the contradiction is reported to the user (see plan.md, "Points for review"). A change to the role
table is one line if the user prefers the assumption.

Each save writes an audit record in the same save through `IRecordsAuditEvents` (`notification-settings.updated`,
`alert-preference.updated` and `.deleted`), with email and phone values masked in the recorded changes (FR-1221, Story 4 #4).
Other organizers' resources are 404, no token 401, missing permission 403 (`TST-04`). Validation: email by the existing address
rule, phone in E.164 form (`+` and 8 to 15 digits), alert kinds and change kinds from the fixed lists, channels from the
registered senders, SMS sender ID 3 to 11 letters or digits starting with a letter, reply-to a valid email, sender name at most
100 characters without control characters.

"Sender identity" (the spec's word) is read as two parts: a global, verified `Notifications:Email:FromAddress` (required at
startup when notifications are on, FR-1236, because mail providers only send from verified addresses and a free per-organizer
`From` is a spoofing risk) and per organizer a display name, a reply-to address and an SMS sender ID. The test message and the
retry call go through the same dispatcher, so an administrator sees the same result path as production (SC-1210).
`POST /notification-messages` has its own rate-limit policy (`notification-test`, default 5 per minute per user).

**Not built.** Self-service preferences for non-administrators (FR-1220 names the administrator) and a per-attendee list.

---

## R127. The per-organizer daily cap (FR-1222)

**Decision.** `notification_daily_counts (tenant_id, day, count)`, primary key on the first two. Planning increments it with one
atomic upsert-with-condition per message (`count < cap`), provider-neutral through EF `ExecuteUpdate` on the existing row and an
insert for the first message of the day, retried once on a unique violation. A message over `Notifications:DailyCapPerOrganizer`
(default 1000, UTC day) is stored as `skipped`, reason `daily-cap`, and counted. Retries do not count again; test messages do.
Skipped rows do not count.

---

## R128. Contact details and personal data (FR-1221)

**Decision.** (a) Display and logs use `ContactMask` (`a***@e***.com`, `+84 *** ** 21`); the messages table stores only the
masked value, a reference and, for test messages only, the address, cleared when the message reaches `sent` or `failed`.
(b) Audit changes store masked values. (c) Metrics never carry recipient, tenant, organizer name or ticket code as a label.
(d) `LoggingMaskOptions` gains the property names `ToAddress`, `Recipient`, `Phone`, `ContactEmail`, `ContactPhone`, so a stray
structured property is masked by the existing enricher (SEC-05). (e) Provider error text is stored as a reason code from a fixed
list plus at most 200 characters of the provider's message passed through the masker, never the raw response. (f) A ticket
code is in no log and no message but the attendee's own confirmation; the existing `ticketcode` masking stays.

---

## R129. Live updates: a SignalR hub, groups by update kind (FR-1223, FR-1224, INT-07, B07)

**Decision.** ASP.NET Core SignalR, hub `LiveHub` at `/api/v1/live`, mapped only when `Live:Enabled`. It uses the existing JWT
authentication and the fallback policy, plus the existing active-organizer requirement, so an anonymous, expired or
suspended-organizer caller is refused with the usual 401 or 403 problem before a connection exists. `CloseOnAuthenticationExpiration`
is on, so a connection ends when its token does.

The hub has **no client-callable methods**; screens only listen (push-only, spec Assumptions). On connect the hub reads the
tenant and roles from `Context.User`, derives the permission set with `RolePermissions.For` (the same function the policies
use), and adds the connection to one group per update kind the user may read:

| Update kind | Needs permission | Group |
|---|---|---|
| `availability` | `ticket-types:read` | `t:<tenant>:availability` |
| `orders` | `orders:read` | `t:<tenant>:orders` |
| `check-ins` | `check-ins:read` | `t:<tenant>:check-ins` |
| `event-changes` | `events:write` | `t:<tenant>:event-changes` |
| `resync` (no data) | any connection | `t:<tenant>:all` |

Group names are built on the server from the validated claim, never from client input, and the sender addresses a group, so
separation happens on the sending side before anything leaves the service (FR-1224). `event-changes` requires `events:write`
rather than `events:read` because door staff hold `events:read` and the clarification says they receive attendance and
availability only. This is one of the plan's points for review.

Authentication transport: the hub accepts the `Authorization` header, which the .NET client and a backend-for-frontend proxy
(feature 008, over SSE or long polling) can send. Accepting `access_token` in the query string, which a browser WebSocket needs,
is off by default (`Live:AllowQueryStringToken`), because tokens in URLs reach proxy and access logs; `access_token` is in the
masked names either way. How the browser reaches the hub is decided in feature 008; this feature only guarantees the header path.

**Rejected.** Server-Sent Events as the only transport (B07 names SignalR / WebSocket); subscribing per event with a
client-chosen ID (needs a lookup per subscribe and gives the client a way to probe IDs; updates carry `eventId`, so a screen
filters locally); client-supplied tenant or group names (FR-1224).

---

## R130. Update shapes, coalescing, resync (FR-1225, FR-1227, FR-1229)

**Decision.** `LiveUpdateConsumer` (name `live-updates`, bound to all seven types) turns an event into one to three updates
(contracts/live-hub.md): `ticket.purchased` and the four order outcomes give `availability` (sold, held, available per
affected ticket type, read now) and, except for purchase, `orders` (order ID, new status, ticket count); `checkin.admitted`
gives `check-ins` (the event's admitted count, read now); `event.changed` gives `event-changes` (the change kinds), plus
`availability` when price or capacity changed. Updates hold identifiers and counts only: never a name, email, phone or ticket
code (FR-1225), and every update has `kind`, `eventId`, `asOf`.

A `LiveCoalescer` per copy holds the latest update per `(tenant, kind, eventId, ticketTypeId)` for `1000 /
MaxUpdatesPerSecondPerSubscriber` ms (default 250 ms) and sends the newest one, so a sale-day burst becomes a bounded stream
and the screen shows the latest figures, not every step (spec edge case). Sends never wait on a subscriber: the consumer
dispatches with a `SendTimeoutMilliseconds` bound and counts a timeout as `dropped`.

Gaps (FR-1227): the hub sends `connected` (server time) to a connection when it joins, which a reconnecting client treats as
"reload now". When the consumer drops or fails an update for an organizer, it sends one `resync` to `t:<tenant>:all` once sending
works again, telling every screen to reload through the usual read calls. Missed updates are never replayed.

---

## R131. More than one copy: the shared queue and the SignalR Redis backplane (FR-1226)

**Decision.** The `live-updates` queue is one shared queue, so one copy handles each event (with `consumed_messages`, once), and
it sends through SignalR with the **Redis backplane** (`Microsoft.AspNetCore.SignalR.StackExchangeRedis` 10.0.15), which
delivers the group message to connections on every copy. `Live:Backplane:Provider` is `Redis` (needs
`Live:Backplane:ConnectionString`, a secret) or `None` (single copy only, logged as a warning at start, used by default locally
and by most tests). The backplane channel prefix is `acme-live`; it uses pub/sub only, so the `allkeys-lru` eviction of the
Compose Redis cannot affect it, and it shares no key and no setting with the feature 011 cache (spec Assumptions).

**Why this and not per-copy queues.** A queue per copy, each sending to its own connections, needs no backplane, but INT-07 and the
constitution require a backplane when more than one instance runs, per-copy queues make "one live-update step" meaningless
for the idempotency rule (R117), and an exclusive per-copy queue is lost with the copy. The shared queue plus backplane
satisfies the rule literally and keeps one consumer path.

If Redis is down the backplane cannot deliver: the push is counted as dropped, the consumer does not retry a stale update, and a
`resync` follows when the backplane returns (R130). Business actions are not affected (FR-1229).

---

## R132. Limits and slow subscribers (FR-1228, FR-1229)

**Decision.** (a) A per-copy `LiveConnectionTracker` refuses a connection over `MaxConnectionsPerUser` (default 5) or
`MaxConnectionsPerOrganizer` (default 200) on this copy with an `Abort` and a count (limits are per copy; the README says so).
(b) Update size is capped at `MaxUpdateBytes` (default 4096); a larger update is replaced by a `resync`. (c) Rate: the coalescer
(R130). (d) Slow or dead sockets: `KeepAliveInterval` 15 s, `ClientTimeoutInterval` 45 s, and the connection buffer limits
(`ApplicationMaxBufferSize`, `TransportMaxBufferSize`) set from `Live:BufferBytes` (default 65 536) so a stuck reader fills a small
buffer rather than memory. (e) The consumer never awaits a subscriber beyond the send timeout.

**Risk, stated plainly.** SignalR applies back-pressure to the sender when one connection's buffer is full, and how that
interacts with the Redis backplane's delivery loop is not something the plan can promise from documentation alone. A test with
a stalled subscriber (R138) measures it: other subscribers must still receive within SC-1206 and memory must stay bounded. If it
fails, the fix is a per-connection bounded channel in front of the hub's send (a `Converge` task), not a change to the design
above.

---

## R133. Settings, switches and startup rules (FR-1230, FR-1231, FR-1236)

Three typed sections (full tables in [contracts/settings.md](contracts/settings.md)): `Messaging`, `Notifications`, `Live`. Each
has `Enabled`, default `false`, so an unset service behaves as before (FR-1231, SC-1208). Startup validation, with the key
named in the message (CB-04):

- `Notifications:Enabled` or `Live:Enabled` without `Messaging:Enabled` stops startup: "`Notifications:Enabled` needs `Messaging:Enabled`" (FR-1230).
- `Messaging:Provider=RabbitMq` needs `Messaging:RabbitMq:ConnectionString`.
- Notifications on needs a valid `Notifications:Email:FromAddress`; `Smtp` needs host and port; `Sns` needs a region.
- `Live:Backplane:Provider=Redis` needs its connection string.
- Numeric limits at zero or below, retry limits above their maximum, `ConsumedRetentionDays < OutboxRetentionDays`, and
  `RetryMaxSeconds < RetryBaseSeconds` are errors.
- While a section is off, nothing but `Enabled` is validated (the feature 011 rule).

Secrets (RabbitMQ connection string, SMTP password, backplane connection string) come from user secrets or a secret store and
join `docs/operations/secrets.md` and its startup check (SEC-04); they are never logged and are masked in options dumps.

When a switch is off nothing of it is registered except the no-op: no hosted service, no consumer, no hub route (a stub
endpoint answers 503 problem `live-updates-unavailable` to an authenticated caller, FR-1231), no new endpoint behaviour, and
the interceptor only clears pending events. The new REST endpoints (settings, preferences, messages) exist whatever the switches
are, because they only read and write the organizer's own settings; with notifications off they say so in `enabled: false` and
the dispatcher never runs.

---

## R134. Provider failure and health (FR-1232, FR-1234)

| Capability | When its provider is down | Visible as |
|---|---|---|
| Events | Relay publish fails: rows stay unpublished, relay backs off, breaker opens; requests unaffected | readiness `messaging` is `Degraded`; `messaging.outbox.pending` and oldest age rise |
| Notifications | Sender fails: messages stay queued, attempts not burned while the breaker is open | `notifications` is `Degraded`; `notifications.messages{status=retrying}` |
| Live updates | Backplane fails: updates dropped, `resync` after recovery | `live` is `Degraded`; `live.updates.dropped{reason=backplane}` |

All three checks report `Degraded` and never `Unhealthy`, tagged `ready` (the feature 011 rule: an optional provider must not
make the service unready, FR-1234). The messaging check also reports `Degraded` when the oldest unpublished row is older than
`Messaging:Outbox:LagWarnSeconds` (default 60), which catches a stuck relay with a healthy broker. The state shows within one
check interval (SC-1209).

---

## R135. Metrics and logs (FR-1235)

Three meters: `Acme.Ticketing.Messaging`, `Acme.Ticketing.Notifications`, `Acme.Ticketing.Live`, added to `OpenTelemetrySetup`
(OBS-05). Instruments and tags in [contracts/telemetry.md](contracts/telemetry.md). Tags come from closed lists (event type,
consumer name, channel, status, reason code, update kind); never tenant, user, organizer, recipient, order or ticket code.
Source-generated log messages through `ILogger<T>` with the correlation ID in scope (the envelope's `correlationId` is put in the
log scope for every delivery, OBS-02), rate-limited for repeating warnings (the feature 011 `LogRateLimiter`). Traces: the relay
publish and each consumer delivery are spans linked by `correlationId`; W3C `traceparent` travels in the AMQP headers so a
purchase and its confirmation appear in one trace.

---

## R136. Local environment (FR-1233, DEL-01)

Compose gets a profile `messaging` with two services: `rabbitmq` (management image, so a developer can see queues, bound to
127.0.0.1, credentials from `.env`) and `mailpit` (SMTP 1025, web UI 8025, bound to 127.0.0.1). The Redis service already in
Compose serves the backplane. `docker compose --profile messaging up -d` plus the `.env.example` keys (`Messaging__Enabled`,
`Notifications__Enabled`, `Live__Enabled`, the RabbitMQ and SMTP settings, `Live__Backplane__Provider=None`) is the one-step setup.
The dev seeder adds notification settings for the sample organizer and one alert preference for its administrator
(`admin@example.test`), so the quickstart works at once; the seeder is idempotent and runs only in Development. Image digests
are pinned in task T002 like the other images. Real SMS is a deployment step and not needed here (spec Assumptions).

---

## R137. What this feature leaves alone (FR-1238, FR-1231)

No change to the feature 011 cache: the interceptor and the new tables are not read by the cached services, the decorators call
the same inner services, and the live consumer reads figures through repositories (live by design), never through the cache
decorators. A test runs the cache suite with all three switches on. No existing endpoint, field, status code or error changes;
the OpenAPI document only gains the new paths, which an updated snapshot test pins. The idempotency middleware is untouched: a
replayed request returns the stored response and never reaches the entity, so it raises no second event (edge case in the
spec).

---

## R138. Tests (FR-1237, SC-1201 to SC-1210)

| Layer | What |
|---|---|
| Unit | Each entity raises exactly the events of R113's table and none for refused, repeated or unchanged cases; envelope and readers (versions); `ConsumerRunner` (duplicate, retry tier, dead, tenant mismatch, suspended organizer, shutdown) with fakes; notification planning (recipients, kinds, actor exclusion, skips, cap, sold-out transitions); dispatcher outcomes and the outage rule; renderer (escaping, caps, fallbacks); validators; masking; role to update-kind mapping; third-channel registration |
| Architecture | `RabbitMQ.Client`, `MailKit`, `AWSSDK.*`, SignalR Redis package only in Infrastructure; SignalR hub types only in Api; Application has no reference to any of them; `Acme.Ticketing.Operations` depends on Application and Infrastructure only and nothing depends on it |
| Integration (PostgreSQL, Memory transport) | Transactional outbox (rollback leaves none; failed purchase leaves none); relay and restart (kill between save and publish); two copies and duplicate delivery (SC-1202); retry, dead and replay through the tool's service class; end-to-end purchase to confirmation in Mailpit; the organizer APIs with the 401/403/404 matrix, validation and audit masking; tenant isolation with 5 organizers and mixed roles (SC-1207); all three switches off: the whole existing suite unchanged (SC-1208) |
| Integration (Testcontainers) | RabbitMQ provider: topology, confirms, tier retries, dead, broker restart mid-run; Mailpit for SMTP; Redis for the backplane with two `ApiFactory` copies (SC-1206); SignalR client tests for each role; stalled subscriber (R132) |
| Fault | Broker, SMTP and Redis cut with a TCP fault proxy (the feature 011 proxy): every business request succeeds with the same response (SC-1203), recovery drains the outbox and the messages (SC-1204) |
| Suites in modes | The existing suite is run with all three switches off (default), on and healthy, and on with each provider unreachable (SC-1208, SC-1209), as in feature 011 |
| Performance (`Category=Performance`, local) | Purchase and check-in p95 with Messaging and Notifications on and the provider down against off, at most 10 % slower (SC-1203); hand-off latency from commit to live update on two copies (SC-1206) |

The restart-at-random run of SC-1201 is a `Category=Performance` style soak test over 1 000 changes, run locally, with the result
recorded in the compliance report like SC-005 and SC-1101.

---

## R139. Documentation and ADRs (spec-level delivery items)

New: ADR 0026 *Domain events through an entity-raised outbox*, ADR 0027 *Notifications: plan, then dispatch, with an outage-safe
retry rule*, ADR 0028 *Live updates: SignalR groups by update kind and a Redis backplane*, ADR 0029 *An operations tool for
dead events*; `docs/operations/messaging.md` (switches, settings, dead events and replay, outbox lag, runbook lines);
`docs/operations/notifications.md` (providers, templates, sender identity, per-organizer files, retention); `docs/live-updates.md`
or a section in `docs/integrations.md` (hub URL, auth, update kinds, reconnect rule, how a client reloads). Updated:
`README.md` (feature list, settings table, structure, Compose profile), `docs/architecture.md` (diagram of the three paths,
decision table to ADR 0029), `docs/integrations.md` (messaging, notification and real-time seams move from "deferred" to
"built"), `docs/operations/secrets.md`, `docs/compliance-report.md` (`INT-02`, `INT-06`, `INT-07` to Pass, evidence
table, known gaps), `CLAUDE.md` (the Phase 1 count and planned-features table, one line each), `.env.example`.

---

## R140. Residual risks, stated once

1. **One duplicate window at the provider** (R123): crash between provider acceptance and the status write sends again, with the
   same provider reference. Narrower than "never", not zero.
2. **Out-of-order consumers** (R118, R122): two copies can notify in either order, and a sold-out moment can be hidden by a
   refund processed in between. Each message is true when sent.
3. **Live updates are best effort** (R117, R131): a crash between the consumed record and the push loses one update; the client
   recovers by `resync` or reload.
4. **Connection limits are per copy** (R132): the organizer cap is `limit × copies`.
5. **Slow-subscriber behavior under the backplane is measured, not assumed** (R132).
6. **SNS provider verified against a fake, not AWS** (R124).
7. **Polling cost**: two queries a second per copy while idle (R114, R123); acceptable at this scale, tunable by settings.
