# Data Model: Domain Events, Notifications and Live Updates

One additive migration, `AddMessagingNotificationsLive`, creates the tables below (PostgreSQL, snake_case names as elsewhere).
All are created whatever the switches are, because the organizer settings endpoints use two of them; with a switch off the
others are never read or written (FR-1231). Primary keys, foreign keys, unique indexes, NOT NULL and max lengths are in the
mappings and the migration (`DAT-05`); the migration is backward compatible and not applied automatically in Production
(`DAT-03`). Terms: **entity** means a class derived from the shared `Entity` base (UUID v7 `id`, `created_at/by`,
`updated_at/by`, concurrency `version`); **record** means an Infrastructure-only row like `JobLease`, with no stamps, no audit.

## Domain events (Domain, no framework)

`Domain/DomainEvents/` holds one record per event type, all deriving from `DomainEvent`:

| Type string | Record | Fields beyond `TenantId`, `OccurredAt` |
|---|---|---|
| `ticket.purchased` | `TicketPurchased` | `OrderId`, `EventId`, `TicketTypes: [(TicketTypeId, Quantity)]` |
| `order.paid` | `OrderPaid` | same shape |
| `order.cancelled` | `OrderCancelled` | same shape |
| `order.refunded` | `OrderRefunded` | same shape |
| `order.expired` | `OrderExpired` | same shape |
| `checkin.admitted` | `CheckInAdmitted` | `EventId`, `TicketId`, `TicketTypeId` |
| `event.changed` | `EventChanged` | `EventId`, `Kinds: [title,dates,status,venue,price,capacity]`, `ChangedBy` (actor user id) |

`IRaisesDomainEvents` (Domain): `IReadOnlyList<DomainEvent> PendingDomainEvents`, `void ClearPendingDomainEvents()`,
implemented explicitly on `Order`, `CheckIn`, `Event`, `TicketType`. No ticket code, name, email, phone, money amount or payment
reference is a field of any event.

## Tables

### `outbox_messages` (record)

| Column | Type | Notes |
|---|---|---|
| `id` | uuid | PK; UUID v7; **is the message ID** |
| `tenant_id` | uuid | NOT NULL; named `Tenant` query filter; not stamped by the tenant interceptor (set from the event) |
| `type` | varchar(50) | NOT NULL; e.g. `order.paid` |
| `version` | int | NOT NULL; 1 |
| `occurred_at` | timestamptz | NOT NULL; UTC microseconds |
| `correlation_id` | varchar(100) | NOT NULL |
| `payload` | text | NOT NULL; JSON `data` of the envelope (max 8 KB, CHECK) |
| `published_at` | timestamptz | null until the relay's confirmed publish |
| `claimed_by` | varchar(100) | null |
| `claimed_until` | timestamptz | null |
| `attempts` | int | NOT NULL default 0; failed publish attempts |
| `last_error` | varchar(200) | null; reason code, no payload |

Indexes: `ix_outbox_unpublished` on `(id)` WHERE `published_at IS NULL` (the relay's scan); `ix_outbox_published` on
`(published_at)` WHERE `published_at IS NOT NULL` (purge). No foreign key to business tables: an event outlives its subject for
audit (spec edge cases).
Append-only for business content: after insert only `published_at`, `claimed_*`, `attempts` and `last_error` change. The mapping
sets the other columns to be ignored on update (`AfterSaveBehavior.Ignore`), and a test proves a changed type or payload is not
saved. Rows are deleted only by the purge job. A database trigger like the one on `check_ins` is not added: the relay and the
purge need legitimate updates and deletes, and the audit trail already covers the business change itself.

### `consumed_messages` (record)

| Column | Type | Notes |
|---|---|---|
| `consumer` | varchar(50) | PK part 1 |
| `message_id` | uuid | PK part 2 |
| `tenant_id` | uuid | NOT NULL |
| `processed_at` | timestamptz | NOT NULL |

Index `ix_consumed_processed` on `(processed_at)` for the purge.

### `dead_events` (record)

| Column | Type | Notes |
|---|---|---|
| `id` | uuid | PK; UUID v7 |
| `tenant_id` | uuid | NOT NULL; named `Tenant` filter (operator tool bypasses it on purpose) |
| `consumer` | varchar(50) | NOT NULL |
| `message_id` | uuid | NOT NULL; the outbox row it points to (no FK, so the purge rule is explicit, R120) |
| `type` | varchar(50) | NOT NULL |
| `reason` | varchar(200) | NOT NULL; reason code plus at most 200 characters, masked |
| `attempts` | int | NOT NULL |
| `dead_at` | timestamptz | NOT NULL |
| `replay_requested_at` | timestamptz | null |
| `replayed_at` | timestamptz | null |

Unique `(consumer, message_id)`; index `(dead_at)`; partial index on `(replay_requested_at)` WHERE `replay_requested_at IS NOT
NULL AND replayed_at IS NULL`.

### `notification_settings` (entity, one row per organizer)

`tenant_id` (unique, `ITenantOwned`), `enabled` bool NOT NULL default false, `language` varchar(10) NOT NULL default `en`,
`sender_name` varchar(100) null, `reply_to` varchar(254) null, `sms_sender_id` varchar(11) null, `attendee_email` bool NOT NULL
default true, `attendee_sms` bool NOT NULL default false, plus the base columns and `version`. Implements `IRecordsAuditEvents`
(`notification-settings.updated`). No soft delete (D05: hard delete for the rest). Not found in the table means the defaults
above, with `enabled` false.

### `alert_preferences` and `alert_subscriptions` (entity with an owned collection)

`alert_preferences`: base columns and `version`, `tenant_id`, `user_id` varchar(100) NOT NULL, `email` varchar(254) null,
`phone` varchar(16) null (E.164). Unique `(tenant_id, user_id)`. Implements `IRecordsAuditEvents`
(`alert-preference.updated`, `alert-preference.deleted`), changes recorded with `email` and `phone` masked.

`alert_subscriptions` (owned, cascade delete): `alert_preference_id` FK, `kind` varchar(20), `channel` varchar(20),
`change_kinds` varchar(100) null (comma list from `title,dates,status,venue,price,capacity`; only valid and only used for
`event-changed`; null means all kinds). PK `(alert_preference_id, kind, channel)`. A subscription for a channel requires the
address of that channel on the preference (validated, and re-checked when planning).

Alert kinds: `order-paid`, `order-cancelled`, `order-refunded`, `order-expired`, `event-changed`, `sold-out`.

### `notification_messages` (record, tenant-owned)

| Column | Type | Notes |
|---|---|---|
| `id` | uuid | PK; UUID v7; returned by the API |
| `tenant_id` | uuid | NOT NULL; `Tenant` filter |
| `event_message_id` | uuid | null for test messages; the outbox message that caused this |
| `kind` | varchar(30) | NOT NULL; `order-paid` (attendee confirmation), `alert-order-paid`, …, `alert-sold-out`, `test` |
| `channel` | varchar(20) | NOT NULL |
| `recipient_kind` | varchar(10) | NOT NULL; `attendee`, `user`, `address` (test) |
| `recipient_ref` | varchar(100) | NOT NULL; order id, user id, or the test message's own id |
| `recipient_masked` | varchar(60) | NOT NULL |
| `dedupe_key` | varchar(200) | NOT NULL; `<kind>:<recipient_kind>:<recipient_ref>:<channel>[:<ticketTypeId>]` |
| `to_address` | varchar(254) | null; **test messages only**, cleared at `sent` or `failed` |
| `status` | varchar(10) | NOT NULL; `queued`, `retrying`, `sent`, `failed`, `skipped` |
| `attempts` | int | NOT NULL default 0 |
| `next_attempt_at` | timestamptz | NOT NULL; due time |
| `claimed_by` / `claimed_until` | varchar(100) / timestamptz | null |
| `reason` | varchar(200) | null; reason code (fixed list) plus masked provider text |
| `created_at` / `updated_at` / `sent_at` | timestamptz | `sent_at` null until sent |
| `expires_at` | timestamptz | NOT NULL; created + `MessageTtlHours` |

Unique `(tenant_id, coalesce(event_message_id, id), dedupe_key)`: planning the same event twice creates one row. Indexes:
`ix_notification_due` on `(next_attempt_at)` WHERE `status IN ('queued','retrying')`; `ix_notification_tenant_created` on
`(tenant_id, created_at DESC, id)` for the list; `(tenant_id, status)`.

Reason codes (fixed list): `channel-off`, `notifications-off`, `no-contact`, `organizer-suspended`, `data-erased`, `daily-cap`,
`invalid-recipient`, `sender-refused`, `provider-rejected`, `provider-unavailable`, `timeout`, `attempts-exhausted`, `expired`.

### `notification_daily_counts` (record)

`tenant_id` + `day` (date, UTC) as primary key, `count` int NOT NULL. Purged after 40 days.

### `sold_out_marks` (record)

`tenant_id` + `ticket_type_id` as primary key, `since` timestamptz NOT NULL. No FK (a deleted ticket type leaves a mark that the
purge job removes when its ticket type is gone; harmless meanwhile).

## Allowed status changes of a notification message

```text
queued ──send ok──────────────► sent
queued ──transient failure────► retrying ──send ok──► sent
retrying ─transient, attempts left─► retrying
queued/retrying ─permanent, attempts exhausted, expired─► failed
failed ──administrator retry──► queued (attempts reset to 0, next_attempt_at = now, expires_at extended)
(planning) ─skip rule──────────► skipped        (terminal; never retried)
sent, skipped: terminal; the retry call refuses them (409)
```

## Settings (typed options)

Full keys, defaults and rules are in [contracts/settings.md](contracts/settings.md): `Messaging`, `Notifications`, `Live`, and
`Jobs:MessagingPurge`.

## Application vocabulary (no persistence)

- `MessageEnvelope(MessageId, CorrelationId, Type, Version, OccurredAt, TenantId, Data)`.
- `ConsumerResult`: `Ack`, `Retry(TimeSpan)`, `Dead(reason)`.
- `OutgoingMessage(MessageId, Channel, To, SenderName, ReplyTo, SmsSenderId, Subject, Text, Html)` and
  `SendOutcome`: `Sent(providerReference)`, `Transient(reason)`, `Permanent(reason)`.
- `LiveUpdate(kind, eventId, asOf, payload)` (shapes in [contracts/live-hub.md](contracts/live-hub.md)); `LiveKind` ↔
  permission table in code, one place (`LiveKinds`).

## What is not stored

Subscribers and live updates (memory only); the rendered text of a message (rebuilt from templates and current data at send
time); attendee phone numbers (none exist today); full contact details of a notification recipient (only masked values, except
the temporary address of a test message).
