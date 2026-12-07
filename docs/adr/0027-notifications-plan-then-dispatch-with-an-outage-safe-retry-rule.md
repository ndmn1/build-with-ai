# 0027. Notifications: plan, then dispatch, with an outage-safe retry rule

- Status: Accepted
- Date: 2026-12-06
- Feature: 012-messaging-notifications-realtime
- Related: R121–R128, R134; INT-06, SEC-04, OBS-04, OBS-05; FR-1211–FR-1222, FR-1232, FR-1234; SC-1203, SC-1204

## Context

Attendees get a confirmation and organizer staff get alerts by email or SMS. Mail and SMS providers are slow, throttle and go down; a
provider outage must never fail a purchase, burn the retries of every waiting message, or send a message twice when two copies run.

## Decision

- **Planning and sending are separate steps.** `NotificationConsumer` (a consumer of ADR 0026) only **plans**: it writes
  `notification_messages` rows in status `queued` in the same transaction as its `consumed_messages` row. It sends nothing. A unique index
  over `(tenant, event message, dedupe key)` makes planning twice create one row. Skips (channel off, no contact, organizer suspended,
  notifications off, data erased, daily cap) become `skipped` rows with a reason from a fixed list, a log line and a counter; nothing throws.
- **A dispatcher sends.** `NotificationDispatchService` runs on every copy, claims due rows with a time-limited conditional update, and per
  message loads the organizer's settings, resolves the address, renders the template and calls `INotificationSender` under a timeout. The
  request path never reaches it (FR-1215).
- **Result mapping.** `Sent` is final. `Transient` (timeout, throttling) moves to `retrying` with `30 s x 2^n` capped at one hour with jitter.
  `Permanent` (invalid address, sender refused) fails at once. Attempts exhausted (default 6) or the message lifetime (default 24 h) fails it.
- **An outage does not burn retries.** Each channel has a circuit breaker (the one from feature 011, in `Infrastructure/Resilience`). After
  five consecutive transient failures the channel opens for 30 s; while open the dispatcher does not claim that channel's rows and does not
  count attempts, then lets one probe through. A one-hour outage leaves every message `queued` or `retrying`; after recovery they drain in
  batches (SC-1204). The lifetime bounds how long a message may wait.
- **The recipient is a reference.** The row stores the order ID or user ID and a masked display value, never the address, which is read when
  sending so an erased order or changed preference is honored. A sent or failed row clears even a transient address.
- **Channels and providers behind one port.** `INotificationSender` per channel, registered as a collection: email `Smtp` (MailKit; Mailpit
  locally, SES's SMTP interface deployed) or `Recording`; SMS `Sns` (AWS SDK, default credential chain) or `Recording`. A third channel is a
  new sender plus templates (a unit test registers a fake one).
- **Templates are files.** `templates/<language>/<kind>.<channel>...`, with `organizers/<tenantId>/` overrides, falling back to `en` and to a
  built-in default, rendered by a logic-free `{{name}}` substitution that escapes per target. The ticket code appears only in the attendee's own
  confirmation.
- **Controls.** A per-organizer daily cap (UTC day, atomic counter), per-organizer settings and per-user alert preferences with an API, a test
  message with its own rate-limit policy, and a sold-out alert derived from a mark row that only one consumer call can insert.

## Alternatives considered

- **Send inside the consumer.** A provider outage would block the queue and burn the message-level retries of every organizer.
- **Send inside the request.** Violates FR-1215: a slow provider slows purchases.
- **A retry counter that counts every failure.** An hour of outage would fail every waiting message.
- **Storing the address on the row.** A second copy of personal data that outlives an erasure.
- **A template engine package (Scriban, Fluid, Razor).** Larger surface and a template-injection risk for what is substitution.
- **Templates in the database.** Needs an editor that is out of scope; harder to review.
- **The built-in `SmtpClient`, a vendor email API, Twilio.** Not recommended by its authors, locks the first release to one account, and B08 says AWS-compatible.

## Consequences

- A purchase is never slowed or failed by a provider; an outage shows as `Degraded` readiness, a queue-depth metric and rows that wait.
- Planning twice or crashing mid-send never creates a second row; only one copy sends a claimed row.
- The SMS number of a buyer is not stored on orders today, so the attendee SMS row is `skipped` with `no-contact` until a phone exists; the seam is `IAttendeeContactReader`.
- A retried failed **test** message has no address left (it was cleared on failure) and fails again with `no-contact`; recorded as a known gap.
- Secrets: the SMTP password is a secret setting (`docs/operations/secrets.md`); the SNS credentials come from the AWS chain.

## Residual risks

- **One duplicate window at the provider.** A crash after the provider accepted a message and before the row says `sent` sends it again with
  the same provider reference (SMTP `Message-ID`, SNS attribute); a provider that de-duplicates drops it. Narrower than "never", not zero (R140.1).
- A sold-out moment can be hidden by a refund processed between payment and the availability read (R140.2).
- The SNS sender is verified against a fake client, not against AWS (R140.6).
- Idle polling costs a query a second per copy (R140.7).
