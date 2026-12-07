# Feature Specification: Domain Events, Notifications and Live Updates

**Feature Branch**: `012-messaging-notifications-realtime`

**Created**: 2026-12-06

**Status**: Draft

**Input**: User description: "Feature 012: messaging, notifications and real-time updates. Today the service does work inline and attendees and organizers only see changes when they refresh. Add three capabilities. (1) Domain events (ticket purchased, order paid, cancelled, refunded or expired, check-in admitted, event changed) are published reliably, with no loss and no duplicates acted on twice, so other parts can react without the request waiting. (2) Attendees get a confirmation and organizers get alerts by email and SMS, per organizer, with failures retried and never blocking the purchase or breaking the order. (3) Organizer and door staff screens receive live updates (for example tickets sold and check-in counts) only for their own organizer. All three are organizer-scoped, off by default like the cache, and the service behaves exactly as before when they are off or the provider is unavailable. Covers checklist items INT-02, INT-06 and INT-07."

## Clarifications

### Session 2026-12-06

- Q: How should the "sold-out" alert be triggered, given that it isn't one of the seven domain event types in FR-1204? → A: Derived by the notification consumer from *order paid*; when that order takes a ticket type's available count to zero, the alert is sent once per ticket type. No new event type.
- Q: Over what period should the per-organizer cap on messages be counted? → A: Per day (UTC), resetting at midnight UTC.
- Q: How should an operator inspect and replay dead events? → A: A command-line tool run by operators, documented in the operations docs; no new API endpoint. Organizers see only their own failed messages (Story 4).
- Q: Who receives an *event changed* alert, and does every change kind alert them? → A: Opted-in users except the user who made the change; a user can choose which change kinds (title, dates, status, venue, price, capacity) they want.
- Q: Who may subscribe to live updates, and which updates may each role receive? → A: Each update kind requires the read permission of the data it shows. Administrators and event managers receive sales, orders, refunds, check-ins and event changes; door staff receive only check-in attendance and ticket availability.

## User Scenarios & Testing *(mandatory)*

Actors in this feature:

- **Attendee**: buys tickets in the storefront (feature 009) or through the API. They want to know the purchase worked, without watching the screen or keeping it open.
- **Organizer user** (administrator, event manager): runs events in the organizer portal (feature 008). They want to hear about sales, refunds and changes as they happen, by message or on screen, and to choose what they are told and where.
- **Door staff**: check attendees in at the door (feature 010). They want the attendance count on their screen to move as colleagues admit people at other doors.
- **Developer / operator**: builds, runs and supports the service. They need all three capabilities to be safe to switch on, safe to lose, and visible in logs and metrics.

Terms used in this spec:

- **Domain event**: a short, durable record that something business-relevant has happened to an organizer's data. The events in scope are: *ticket purchased*, *order paid*, *order cancelled*, *order refunded*, *order expired*, *check-in admitted* and *event changed* (see FR-1204).
- **Publishing**: recording a domain event so that other parts of the system can react to it later, without the request that caused it waiting for them.
- **Consumer**: a part of the system that reacts to a domain event (sending a message, pushing a live update).
- **Notification**: a message sent to a person by **email** or **SMS** because of a domain event. A **channel** is email or SMS. A **provider** is the outside service that actually delivers a channel.
- **Live update**: a small change notice pushed to an open screen while the person is looking at it, so the screen updates without a refresh.
- **Subscriber**: an open screen that receives live updates.
- **Switch**: a setting that turns one capability on or off. This feature has three: events, notifications, live updates.

This feature changes no existing endpoint, field, status code or error for purchase, payment, refund, cancel, expiry, check-in or event editing. What it adds is: the three capabilities, the settings that control them, a way for organizers to manage their notification preferences, a way for screens to subscribe to live updates, and the logs and metrics an operator needs.

### User Story 1 - Domain events are published reliably (Priority: P1)

When an attendee buys a ticket, an order is paid, cancelled, refunded or expires, a ticket is admitted at the door, or an event is changed, the service records a domain event for it. The event is recorded together with the change that caused it: either both happen or neither does. The event is then handed to its consumers after the request has finished. A consumer that receives the same event twice acts on it once.

**Why this priority**: Notifications and live updates are both built on domain events. A lost event means a missing confirmation or a stale screen; a repeated event means a double SMS or a double-counted sale. Reliable events with a safe-to-repeat delivery are the foundation, and they are also valuable alone: other parts can react to the business without the request waiting.

**Independent Test**: With only events switched on, perform each of the seven business actions and check that exactly one matching event is recorded and handed to a test consumer. Then deliver one of those events to the consumer a second time and check that its effect happened once.

**Acceptance Scenarios**:

1. **Given** events are on, **When** an attendee completes a purchase, **Then** a *ticket purchased* event and, once payment succeeds, an *order paid* event are recorded, each naming the organizer, the order and the time it happened, and each handed to consumers after the purchase response is sent.
2. **Given** events are on, **When** an order is cancelled, refunded or expires through its normal path (customer, organizer or background expiry), **Then** one event of the matching kind is recorded per such change, and none when the order was already in that state.
3. **Given** events are on, **When** door staff admit a ticket, **Then** one *check-in admitted* event is recorded; **When** a scan is refused, **Then** none is.
4. **Given** events are on, **When** an organizer user changes an event (title, dates, status, venue, ticket price or capacity), **Then** one *event changed* event is recorded naming what kind of change it was.
5. **Given** a change that fails or is rolled back (for example a refused purchase, or a conflict on update), **When** the request ends, **Then** no event is recorded for it.
6. **Given** the service stops right after a change was saved and before consumers were reached, **When** it starts again, **Then** the event is still handed to consumers; none is lost.
7. **Given** a consumer receives the same event twice (redelivery, a second copy of the service, a restart), **When** it processes both, **Then** its effect (one message sent, one counter step) happens once.
8. **Given** a consumer keeps failing on one event, **When** its retries are used up, **Then** the event is set aside in a place where an operator can see it and replay it, and other events keep flowing.
9. **Given** events are off, **When** any of the seven actions happens, **Then** nothing is recorded, nothing is handed on, and the service behaves exactly as before this feature.

---

### User Story 2 - Attendees get a confirmation and organizers get alerts (Priority: P1)

When an order is paid, the attendee receives a confirmation by email (and by SMS when the organizer has enabled it and the attendee gave a phone number). Organizers choose, per organizer, which of their users are alerted about which events (for example *order paid*, *order refunded*, *event changed*, and a sold-out alert), on which channel (email, SMS), and to which address or number. Sending happens after the request has ended; if the provider fails, the sending is retried, and the purchase and the order are never held up, failed or changed by it.

**Why this priority**: This is the visible value of the feature for the people who pay and the people who sell. A purchase with no confirmation raises support cost and doubt. It is P1 together with Story 1, but it cannot be delivered without it.

**Independent Test**: With events and notifications on and a test provider that records what it receives, pay an order and check that one confirmation arrives for the attendee and one alert for each organizer user who asked for that alert, on the chosen channel. Make the provider fail and check that the purchase still succeeds, the order is still paid, and the message is delivered once the provider works again.

**Acceptance Scenarios**:

1. **Given** notifications are on and an order is paid, **When** the order-paid event is processed, **Then** the attendee gets one confirmation on email, with the event name, date, venue, ticket list and order reference, in the language and with the organizer's name and sender identity that the organizer has set.
2. **Given** an organizer user has asked for an *order refunded* alert by SMS, **When** an order of that organizer is refunded, **Then** that user gets one SMS; **When** an order of another organizer is refunded, **Then** they get nothing.
3. **Given** an organizer user has not asked for any alert, **When** events happen, **Then** they are sent none (no default alerts to users who did not ask), and the attendee confirmation is still sent.
4. **Given** the provider is down or answers with an error, **When** an order is paid, **Then** the purchase response is the same success as without the provider, the order is paid, and the message is retried later with growing gaps.
5. **Given** a message has failed and is retried, **When** it finally succeeds, **Then** the recipient receives it once; **When** all retries are used up, **Then** it is marked failed, set aside for an operator, and the failure is visible in logs and metrics, never as an error to the attendee or organizer.
6. **Given** the same order-paid event is processed twice, **When** both runs finish, **Then** the attendee got one confirmation.
7. **Given** the attendee gave no email address, or the organizer has not set up the channel, **When** an order is paid, **Then** nothing is sent on that channel, the skip is logged with its reason, and nothing fails.
8. **Given** a message text that contains a ticket code or contact detail, **When** the message is logged or recorded, **Then** codes and full addresses and numbers are masked, as for other logs in the service.
9. **Given** notifications are off, or events are off, **When** an order is paid, **Then** nothing is sent and the service behaves exactly as before.
10. **Given** an organizer user asked for the sold-out alert and notifications are on, **When** an order is paid and takes a ticket type's available count to zero, **Then** that user gets one sold-out alert for that ticket type; **When** the same order-paid event is processed again, or later paid orders find the count already at zero, **Then** no second alert is sent for that sold-out state.

---

### User Story 3 - Organizer and door staff screens update live (Priority: P2)

An organizer user watching an event, or door staff on the check-in screen, receives live updates: tickets sold, tickets available, orders paid, refunds, and attendance counts as people are admitted. The screen updates without a refresh. A subscriber receives updates only for its own organizer, and only for what its role may see; it never receives anything for another organizer, and a subscriber that is not signed in receives nothing.

**Why this priority**: It makes sale days and door queues visible in real time, but each screen still works by refreshing, so it can follow the first two stories. It carries the strongest isolation rule of the three, so it gets its own acceptance tests.

**Independent Test**: With events and live updates on, open two subscribers for organizer A and one for organizer B, pay an order for A, and check that both A subscribers receive the update and B receives nothing. Then check the same with a door-staff subscriber and a check-in.

**Acceptance Scenarios**:

1. **Given** live updates are on and a signed-in organizer user subscribes, **When** an order of their organizer is paid, **Then** they receive a live update within a few seconds with the new tickets sold and tickets available for the affected ticket types.
2. **Given** door staff are subscribed for an event, **When** a ticket of that event is admitted at any door, **Then** they receive the new attendance count for that event.
3. **Given** subscribers of organizers A and B, **When** something happens to organizer A, **Then** B receives nothing, and nothing in an update reveals that other organizers or events exist.
4. **Given** a caller who is not signed in, or whose token is expired, or who belongs to a suspended organizer, **When** they try to subscribe, **Then** they are refused as other calls of the service refuse them, and receive nothing.
5. **Given** a signed-in caller who lacks the permission to read the data of an update (for example door staff and revenue figures), **When** such an update is sent, **Then** they do not receive it; door staff receive attendance and availability only.
6. **Given** a subscriber whose connection drops and returns, **When** it reconnects, **Then** it can tell that it missed updates and reload the current figures with the usual read calls; missed updates are not replayed from the past.
7. **Given** more than one copy of the service is running, **When** an order is paid on one copy, **Then** subscribers connected to any copy receive the update.
8. **Given** live updates are off, **When** a screen tries to subscribe, **Then** it is told the capability is not available, and every screen keeps working by refresh exactly as before.

---

### User Story 4 - Organizers manage what they are told and where (Priority: P2)

An organizer administrator sets, for their own organizer only: whether notifications are enabled at all, the sender identity and name shown to attendees, which attendee confirmations are sent (email, SMS), and for each organizer user which alerts they receive on which channel and address. They can send a test message to a channel to check it, see recent notification results (sent, retrying, failed) and ask for a failed one to be tried again.

**Why this priority**: "Per organizer" is a stated requirement. Without this story, only a global setting exists and one organizer's choices would apply to everyone. It follows Stories 1 and 2 because it configures them.

**Independent Test**: Create preferences for organizers A and B with different alerts and channels, trigger the same event for both, and check each got only what they chose. Read A's preferences as B and check it is the usual "not found".

**Acceptance Scenarios**:

1. **Given** organizer A has switched attendee SMS off, **When** A's order is paid, **Then** the attendee gets an email only; organizer B, with SMS on, sends both.
2. **Given** an organizer administrator, **When** they read or change preferences, **Then** they see and change only their own organizer's; another organizer's id gives the same "not found" as any other cross-organizer read.
3. **Given** a user without the permission to manage notifications, **When** they try to change preferences, **Then** they get the usual "forbidden".
4. **Given** a preference change, **When** it is saved, **Then** an audit record is written in the same transaction, naming the user and what changed (contact details masked).
5. **Given** a wrong value (an address that is not an email, a number that is not a phone number, an unknown alert kind), **When** it is saved, **Then** it is refused with the usual validation problem and nothing is stored.
6. **Given** a failed notification is visible in the recent results, **When** an administrator asks to try it again, **Then** it is queued once more and, if it works, shows as sent; a notification already sent cannot be sent again this way.

---

### Edge Cases

- A purchase, payment, refund or check-in succeeds while the message store, the notification provider or the live-update path is down: the business action succeeds, and the event or message is delivered when the path returns.
- The same business change is reached twice (a retried client request with the same idempotency key, a repeated provider webhook): only one event is recorded, because the change itself happens once.
- A burst of paid orders on sale day: events are processed in the background at their own pace; the request path does not slow down, and live updates for the same ticket type may be merged so a screen receives the latest figures, not every step.
- An organizer is suspended or deleted while events for it are waiting: waiting messages are not sent and waiting live updates are dropped; the events stay recorded for audit.
- An event arrives for an order whose attendee data has since been erased or anonymized: nothing is sent, the skip is logged, nothing fails.
- Messages for one organizer fail repeatedly (bad number, provider rejects the sender): they are set aside and do not hold back other organizers' messages.
- A consumer is deployed with a new version of an event shape while older events are still waiting: older events are still understood (events carry a type and a version).
- A very large event list or order (many tickets): the confirmation lists them all or a capped number with a total, never fails to send because of size.
- A live-update subscriber is slow or stuck: it is dropped after a limit, and does not slow others or the request path.
- Time zones: dates in messages and screens are shown in the event's own time zone, as elsewhere in the service.
- A person asks for no more messages: the organizer user turns off their alerts; attendee confirmations are transactional and follow the organizer's settings, not a per-attendee list, in this release.

## Requirements *(mandatory)*

### Functional Requirements

**Domain events (INT-02)**

- **FR-1201**: The service MUST record a domain event for each of the seven business changes in FR-1204, in the same transaction as the change, so that the change and its event either both happen or neither does.
- **FR-1202**: Recorded events MUST be handed to their consumers after the request that caused them has finished, so that no request waits for a consumer. A consumer being slow, failing or absent MUST NOT change the response, status code or duration class of that request.
- **FR-1203**: Delivery MUST be at least once: a recorded event that has not been handed on MUST survive a restart or a crash of any copy of the service and MUST still be handed on afterwards.
- **FR-1204**: Each event MUST carry a unique message ID, a correlation ID that ties it to the originating request or job, a type, a version number, the time it happened, the organizer it belongs to and the identifiers needed by consumers (order, event, ticket type or ticket as applicable, and, for *event changed*, the user who made the change). The types are: ticket purchased, order paid, order cancelled, order refunded, order expired, check-in admitted, event changed (with the kind of change). Events MUST NOT contain secrets, payment details or full contact details. The sold-out alert is not an event type: the notification consumer derives it from *order paid* when the order takes a ticket type's available count to zero, once per ticket type per sold-out state.
- **FR-1205**: Every consumer MUST act on a given message ID once, however many times it is delivered, including delivered to different copies at the same time.
- **FR-1206**: An event that a consumer cannot process after a limited number of tries with growing gaps MUST be set aside as dead, with its reason, in a place an operator can inspect, and MUST be possible to replay, by an operator-run command-line tool documented in the operations docs (no new API endpoint). A dead event MUST NOT block other events, and MUST NOT delay events of other organizers.
- **FR-1207**: Events of one organizer MUST be kept apart from those of every other organizer in storage, in delivery and in anything a consumer reads, in the same way as all other organizer data (organizer taken from the validated token or the job, never from a client header or message content alone).
- **FR-1208**: Events of the same order or the same ticket MUST reach consumers in the order in which they happened, or consumers MUST give the same result when they arrive out of order.
- **FR-1209**: Recorded events that have been handed on MUST be kept for a limited, configurable time and then removed by a background job; dead events are kept until an operator removes them or a longer limit passes.
- **FR-1210**: No event MUST be recorded for a change that did not happen: refused, rolled back, repeated by idempotency or already in the target state.

**Notifications (INT-06)**

- **FR-1211**: When an order is paid, the attendee MUST receive one confirmation on each channel the organizer has enabled for attendees and for which the attendee gave contact details.
- **FR-1212**: Organizer users MUST receive alerts only for the alert kinds they chose, on the channels and to the addresses they chose, for events of their own organizer only. A user who chose nothing receives nothing. For *event changed*, the user who made the change MUST NOT be alerted about it, and each user MUST be able to choose which change kinds (title, dates, status, venue, price, capacity) alert them.
- **FR-1213**: Two channels MUST be supported: email and SMS. Adding another channel later MUST NOT require changing existing business code.
- **FR-1214**: Message text MUST come from templates that can be changed without changing the program, one per event kind and channel, with the organizer's name and sender identity filled in, and with a safe default when the organizer has set none. Values put in a template MUST be escaped for the channel.
- **FR-1215**: Sending MUST be done after the request, from the background, and MUST NOT block, delay, fail or alter a purchase, payment, refund, cancel, expiry, check-in or event change under any provider state (down, slow, rejecting, rate-limiting).
- **FR-1216**: A failed send MUST be retried a limited number of times with growing gaps; after the last try it MUST be marked failed, set aside and counted. Permanent refusals (invalid address or number) MUST NOT be retried.
- **FR-1217**: A message MUST be sent to one recipient on one channel for one event once: repeats of the event, retries after a partial success and restarts MUST NOT produce a second copy.
- **FR-1218**: Each message attempt MUST be recorded per organizer with its event, channel, masked recipient, status (queued, retrying, sent, failed, skipped), attempt count, time and reason, and MUST be readable by that organizer's administrators only.
- **FR-1219**: Sending on a channel MUST be skipped, with a logged reason and no error, when the organizer has not enabled the channel, the recipient has no contact detail for it, the organizer is suspended, or the recipient's data has been erased.
- **FR-1220**: Per organizer, an administrator MUST be able to read and change: whether notifications are on, the sender name and identity, which attendee confirmations are sent on which channels, and for each of their users the alert kinds, channels and contact details. They MUST be able to send a test message and to ask for a failed message to be tried again. Changes MUST be validated, permission-checked and audited in the same transaction.
- **FR-1221**: Contact details MUST be masked in logs, audit records, metrics and error messages, and a ticket code MUST never appear in a message other than in the attendee's own confirmation.
- **FR-1222**: The number of messages one organizer can send per day (UTC, resetting at midnight UTC) MUST be capped by a configurable limit, so one organizer cannot exhaust the provider for others; messages over the limit are marked skipped with a reason and counted.

**Live updates (INT-07)**

- **FR-1223**: Signed-in users MUST be able to subscribe to live updates. Subscribing MUST require the same authentication, permission and organizer checks as the data it exposes; an anonymous, expired or suspended-organizer caller MUST be refused.
- **FR-1224**: A subscriber MUST receive updates only for its own organizer, and only those kinds its permissions allow to read: each update kind requires the read permission of the data it shows, so administrators and event managers receive sales, orders, refunds, check-ins and event changes, and door staff receive only check-in attendance and ticket availability. Organizer separation MUST be applied on the sending side, before any update leaves the service, not by the screen.
- **FR-1225**: Updates MUST carry the new figures or a clear pointer to what to reload: for sales (tickets sold, held and available per ticket type), orders (paid, refunded, cancelled, expired), check-ins (attendance count for the event) and event changes (what changed). They MUST contain no personal data of attendees (name, email, phone, ticket code).
- **FR-1226**: Updates MUST reach subscribers on any copy of the service, whichever copy handled the change.
- **FR-1227**: Subscribers MUST be able to detect a gap (a lost connection, a restart, dropped updates) and recover by reading current state with the existing read calls. Missed updates are not replayed.
- **FR-1228**: The number of subscribers per user and per organizer, the size of an update and the rate of updates sent to one subscriber MUST be limited by configurable values, so a slow or malicious subscriber cannot slow the service or other subscribers.
- **FR-1229**: Live updates MUST never delay, fail or alter the business change that caused them, and a subscriber that cannot keep up MUST be dropped, not waited for.

**Switches, resilience and operations (all three)**

- **FR-1230**: The service MUST have three independent switches (events, notifications, live updates). Each MUST be **off** when it is not set at all. Notifications and live updates MUST need events on: turning them on without events is a clear startup error stated in the log, not a silent no-op.
- **FR-1231**: When a switch is off, or its connection details are missing, the service MUST behave exactly as before this feature: same responses, same data, same speed class, no new tables read or written on that path, and a live-update subscribe attempt MUST say the capability is unavailable.
- **FR-1232**: When a switch is on and its provider becomes unreachable, the service MUST keep serving every request as before. Events recorded in the meantime MUST be handed on when the provider returns. Behavior while the provider is down MUST be visible in logs and metrics.
- **FR-1233**: Local development MUST be able to turn all three on with a documented, one-step setup that includes a local stand-in for the message path, for the email provider (a mail catcher) and for the live-update path, without outside accounts or costs.
- **FR-1234**: The service MUST report health for each switched-on capability separately, without making the whole service unhealthy because an optional provider is down.
- **FR-1235**: The service MUST expose logs, traces and metrics for each capability: events recorded, handed on, retried, dead and their age; messages queued, sent, retried, failed, skipped per channel; subscribers connected, updates sent and dropped. Metrics MUST NOT carry organizer names, contact details or ticket codes as labels.
- **FR-1236**: Settings MUST be validated at startup with clear errors for impossible values (limits at zero or below, retry limits above a maximum, a missing sender identity when notifications are on); secrets for providers MUST come from the same secret path as other secrets, never from the repository.
- **FR-1237**: The behavior under FR-1231 and FR-1232 MUST be tested for each capability: with it off, with it on and healthy, and with it on and its provider unreachable.
- **FR-1238**: Nothing in this feature MUST change what the existing read cache (feature 011) returns or when it is invalidated.

### Key Entities *(include if feature involves data)*

- **Domain event**: one recorded business change. Message ID, correlation ID, type, version, time it happened, organizer, subject identifiers, delivery state (waiting, handed on, dead), tries and last reason. Appended in the same transaction as the change; never edited except for delivery state.
- **Consumer record**: the note that one consumer has already processed one message ID, so a repeat is ignored.
- **Dead event**: an event set aside after the last try, with its reason and count, kept for operator inspection and replay.
- **Notification settings (per organizer)**: whether notifications are on, sender name and identity, which attendee confirmations are sent per channel, the daily message cap.
- **Alert preference (per organizer user)**: alert kinds the user wants, each with a channel and a contact detail.
- **Message template**: the text for one event kind and channel, with a safe default; may be set per organizer.
- **Notification message**: one message to one recipient on one channel for one event, with masked recipient, status, attempts and reason.
- **Live update**: a short, personal-data-free notice of new figures or of a change, sent to the subscribers of one organizer; not stored.
- **Subscriber**: an open screen, tied to a signed-in user and one organizer, with a role-based set of update kinds it may receive.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-1201**: Across 1,000 purchases, refunds, expiries, check-ins and event changes, with the service stopped and restarted at random during the run, 100 % of the successful business changes have exactly one recorded event and 100 % of those events reach their consumers, and 0 events exist for changes that failed.
- **SC-1202**: Each event is delivered to a consumer at least twice in a test (redelivery and a second copy of the service), and in 100 % of cases its effect (one message, one live-update step) happens once.
- **SC-1203**: With the notification provider fully down, 100 % of purchases, payments, refunds, cancellations and check-ins succeed with the same response as with the provider up, and the 95th percentile of those requests is no more than 10 % slower than with notifications switched off.
- **SC-1204**: When the provider returns after an outage of up to one hour, 100 % of the confirmations waiting are delivered within 15 minutes, each once.
- **SC-1205**: In normal operation, an attendee receives the confirmation within 1 minute of payment for 99 % of paid orders.
- **SC-1206**: A subscriber receives the update for a paid order or an admitted ticket within 3 seconds for 95 % of updates, also when the change was handled by another copy of the service.
- **SC-1207**: In tests with at least 5 organizers and mixed roles, 0 events, messages or live updates reach a recipient or subscriber of another organizer, and 0 reach a role not permitted to see them.
- **SC-1208**: With all three switches off, the full existing test suite passes without change, and no existing response differs (status, body, headers).
- **SC-1209**: With any switched-on provider unreachable, the full existing test suite still passes in the same way, and the operator can see the state of each capability in health, logs and metrics within one minute.
- **SC-1210**: An organizer administrator can set up their notification choices (sender, attendee channels, one alert for themselves) and confirm them with a test message in under 5 minutes, without help.
- **SC-1211**: Support questions of the kind "I paid but got no confirmation" and "the screen shows old sales" fall by at least half for organizers who switch the capabilities on, measured over the first full month of use.

## Assumptions

- This feature follows features 001 to 007 and 011. Orders, payments, refunds, cancellation, expiry and check-in exist; their business rules do not change. The organizer is the tenant, and the organizer-isolation, audit, idempotency, error-format and permission rules of the earlier features apply unchanged.
- The seven event types in FR-1204 are the complete set for this release. Other changes (venue edits, user changes) produce no event yet; adding one later does not require reworking existing code.
- Attendees give an email address, and optionally a phone number, at purchase (feature 004). Where no phone number is stored today, SMS to attendees applies only once one is given; this feature does not add it to the purchase flow.
- Attendee confirmations follow the organizer's settings; there is no per-attendee unsubscribe or marketing consent in this release, and only transactional messages are sent.
- Message language: one language per organizer, set in the notification settings, with English as the default; per-attendee language choice is out of scope.
- Roles: the organizer administrator manages notification settings; the event manager can read recent results; door staff receive only attendance and availability live updates. Exact permission names are decided in planning, following the existing permission scheme.
- Retention defaults (handed-on events, message records, dead events) are decided in planning and are settings.
- Real providers for email and SMS are chosen in planning and are replaceable behind an application seam (as the payment gateway is). In local development, a mail catcher and a recording stand-in for SMS are used; real SMS delivery is a configuration step for deployment and is not needed to complete this feature.
- Live updates are push-only to screens; screens never send business changes through the live path. The existing read calls stay the source of truth.
- The three capabilities are independent of the Redis cache (feature 011), and may share its running services but not its keys or settings.
- Out of scope: push notifications to phones, chat tools, webhooks to organizer systems, per-attendee preference centers, message scheduling or reminders before an event, bulk marketing sends, and an organizer-facing editor for templates (templates are changed by developers or operators in this release).
