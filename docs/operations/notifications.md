# Operations: notifications

For the person who runs the service. Attendees receive a confirmation when an order is paid, and organizer staff can subscribe to alerts (order paid,
cancelled, refunded, expired, event changed, sold out) by email or SMS. A request never sends anything: the consumer plans messages and a dispatcher sends
them ([ADR 0027](../adr/0027-notifications-plan-then-dispatch-with-an-outage-safe-retry-rule.md)). It needs events on ([messaging](messaging.md)).

## Switches and providers

| Setting | Meaning |
|---|---|
| `Notifications:Enabled` (default `false`) | needs `Messaging:Enabled`. Off: nothing planned, nothing sent, no new readiness check. |
| `Notifications:Email:Provider` | `Smtp` (MailKit) or `Recording` (kept in memory and logged; tests and demos) |
| `Notifications:Sms:Provider` | `Sns` (AWS SNS) or `Recording` (the local default: no SMS account is needed) |

Each organizer also has its own settings (the organizer administrator manages them through `/api/v1/notification-settings`): notifications on or off, language,
sender name, reply-to, SMS sender ID, and whether attendees get email and SMS confirmations. Alert preferences per user are under `/api/v1/alert-preferences`.
Both need `notifications:read` or `notifications:manage`, which only `organizer-admin` holds.

### Email (SMTP)

Locally Mailpit (`docker compose --profile messaging up -d`; web UI `http://localhost:8025`) takes mail on port 1025 with `Notifications:Email:Smtp:Security=None`.
Deployed, use a relay over TLS: Amazon SES's SMTP interface works as is. `Security` `None` outside Development is a startup error. The password
(`Notifications:Email:Smtp:Password`) is a [secret](secrets.md), required when a user name is set.

**Sender identity.** `Notifications:Email:FromAddress` is required at startup when notifications are on. It is global on purpose: mail providers send only from a
verified identity, and a free per-organizer `From` would let one organizer spoof another. Per organizer only the display name and the reply-to differ.
Verify the identity at the provider before the first send: for SES verify the domain (DKIM) or the address, and move out of the sandbox for real recipients.

**Mail domain setup notes.** Publish SPF and DKIM records for the sending domain (and DMARC at `p=none` first, then tighten), use a dedicated sending subdomain,
and send from an address whose domain you control. Bounces and complaints are handled at the provider; this release does not read them back, so a hard
bounce shows as a `permanent` failure only when the SMTP server refuses at send time.

### SMS (SNS)

`Sns` publishes to a phone number with the AWS SDK. Credentials come from the default AWS chain (an instance or task role; a secret store injects them
when deployed), never from a setting. Set `Notifications:Sms:Sns:Region`; `ServiceUrl` is for an emulator only. Limits to plan for: new AWS accounts start in the SMS
sandbox (verified numbers only) and have a small monthly spend limit; some countries need a registered sender ID or origination number; an SMS is limited
in length (the renderer cuts it) and charged per segment. The sender is verified against a fake of the AWS client in this release, not against AWS, so run the
first send in a real account by hand. A buyer's phone number is not stored on orders today, so the attendee SMS row is recorded as `skipped` with `no-contact`.

## Templates

Files, not code or database rows. `Notifications:TemplatesPath` (default `templates`, copied next to the application and into the image). For one kind and channel
the service looks for `organizers/<tenantId>/<language>/...`, then `<language>/...`, then `en/...`, then a built-in default, so a missing file never stops a send.

Names: `<kind>.email.subject.txt`, `<kind>.email.txt`, optional `<kind>.email.html`, `<kind>.sms.txt`; kinds are `order-paid` (attendee confirmation),
`alert-order-paid`, `alert-order-cancelled`, `alert-order-refunded`, `alert-order-expired`, `alert-event-changed`, `alert-sold-out` and `test`.
A template uses `{{name}}` placeholders from a fixed list per kind; there are no loops, includes or code. Values are escaped for the target; the ticket list is built in
code and capped at `Notifications:MaxTicketsListed` (20) with "and N more". The ticket code appears only in the attendee's own confirmation. Only `en` ships.
To change the text for one organizer, put files under `organizers/<tenantId>/en/`; an organizer-facing editor is not built.

## Behavior to know

- **Retries.** Transient failures retry after 30 s doubling to one hour (`RetryBaseSeconds`, `RetryMaxSeconds`) with jitter, at most `MaxAttempts` (6) and for at most
  `MessageTtlHours` (24). A permanent failure (invalid address, sender refused) fails at once.
- **An outage does not burn retries.** Each channel has a breaker (`BreakerFailures` 5, `BreakerOpenSeconds` 30). While open, that channel's rows are left alone and attempts
  do not grow; after recovery they drain in batches of `DispatchBatchSize` (50) with `Concurrency` (8). `/health/ready` shows `notifications` as `Degraded` while a breaker is open.
- **One duplicate window.** A crash after the provider accepted a message and before the row says `sent` sends it again with the same provider reference. A provider that de-duplicates drops it.
- **Daily cap.** `DailyCapPerOrganizer` (1 000 per UTC day) protects the provider account; a message over it is stored as `skipped` with reason `daily-cap`. Test messages count.
- **Retention.** Finished message rows are purged after `RecordRetentionDays` (30) by `messaging-purge`.
- **Privacy.** A row stores a reference and a masked recipient, never the address (except a test message's address until it is sent or fails). Logs mask contact details and ticket codes.

## Metrics and alerts

Meter `Acme.Ticketing.Notifications`: `notifications.messages` (tags `channel`, `status`, `reason`), `notifications.send.duration`, `notifications.breaker.state` (0 closed, 1 half-open, 2 open),
`notifications.queue.depth`. Suggested alerts: breaker open for ten minutes; queue depth growing for fifteen minutes; `failed` count rising (look at `reason`).

The organizer administrator can see recent messages and their results at `GET /api/v1/notification-messages`, send a test message (`POST /notification-messages`, 5 a minute) and retry a failed one
(`POST /notification-messages/{id}/retries`). Known gap: a retried failed *test* message has no address left (it is cleared when the message fails) and fails again with `no-contact`; send a new test instead.
