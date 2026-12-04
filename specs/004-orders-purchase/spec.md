# Feature Specification: Orders and Ticket Purchase

**Feature Branch**: `004-orders-purchase`

**Created**: 2026-12-03

**Status**: Draft

**Input**: User description: "Orders: idempotent ticket purchase, seat concurrency, payment sandbox"

## Clarifications

### Session 2026-12-03

- Q: How does an attendee identify themselves to the service? → A: They sign in through the same identity provider with an "attendee" role, and their credential names the organizer whose events they buy; buying from another organizer needs a separate sign-in.
- Q: Which payment journey should the service support? → A: The attendee's app gets a one-time payment token from the provider; the service charges that token and answers at once. No hosted payment page and no provider notifications.
- Q: Are refunds part of this feature? → A: Yes, full refunds of a paid order by an organizer administrator; partial refunds are out of scope.
- Q: If the payment provider doesn't answer and the order's hold runs out while the result is still unknown, what happens to that order's tickets? → A: The tickets stay kept for this attendee while the payment result is unknown, for up to a set extra time (default 10 minutes after the hold ends). During that time the service asks the provider for the result. If the provider confirms the payment, the order becomes "paid". If it reports no charge, or the extra time runs out without a confirmation, the order expires and the tickets go back on sale.
- Q: How should the service handle an order whose total is 0, for example when every ticket in it is free? → A: An order with a total of 0 skips payment. Placing it makes it "paid" and issues its tickets at once, in the same all-or-nothing step, with no hold and no call to the provider.
- Q: What should stop an order from being refunded twice when an administrator clicks twice or two administrators refund it at the same moment? → A: A refund needs a request key, the same as placing and paying. In addition, only one refund of an order can be in progress at a time: a second one gets "conflict" while the first runs, and "already refunded" afterwards. The provider is asked for at most one refund per order.

### Planning decisions accepted 2026-12-03

- A charge that the provider confirms only after the order has expired (extra period ended) is refunded automatically in full, with the system as actor and its own audit record; the order stays "expired" and gets no tickets (FR-314, FR-325).
- An event cannot be deleted while one of its orders has a payment in progress or with an unknown outcome; once an event is deleted, its orders awaiting payment can no longer be paid (FR-311, FR-321).

## User Scenarios & Testing *(mandatory)*

Actors in this feature:

- **Attendee**: a person who buys tickets for an organizer's event. Attendees sign in through the same identity provider as organizer users, with the role "attendee" and a credential that names the organizer whose events they buy (feature 002 rules apply unchanged). An attendee is known by their identifier from the identity provider; buying from two organizers means two separate sign-ins.
- **Organizer (tenant)** and **organizer user** (from features 002 and 003): see their organizer's orders and refund them, according to their role (see FR-322).
- **Payment provider**: an external service that takes the payment. In this feature only its test (sandbox) environment is used; no real money moves.
- **Developer / operator**: builds, runs and supports the service.

Terms used in this spec:

- **Order**: one attendee's purchase of tickets for one event. It has one or more lines, each a ticket type and a quantity.
- **Hold**: the period after an order is placed during which its tickets are kept for the attendee while they pay (default 15 minutes).
- **Available tickets** of a ticket type: its quantity offered minus tickets sold minus tickets held by orders whose hold is still running (or that are in the extra period of FR-314 because a payment's outcome is unknown).
- **Ticket**: one admission issued for a paid order, with a unique code that later features turn into a QR code (feature 009) and scan at the door (feature 006).
- **Request key**: a unique value the caller sends with a purchase or payment request, so that sending the same request again (for example after a dropped connection) has no further effect.

### User Story 1 - An attendee reserves tickets without overselling (Priority: P1)

An attendee picks one or more ticket types of an event and the number of tickets of each, and places an order. The service checks that enough tickets are available, keeps them for the attendee for the hold period, and returns the order with its total price. However many attendees try to buy the last tickets at the same moment, the service never sells more tickets than are offered.

**Why this priority**: Selling tickets is the core of the product, and overselling is the most visible failure at an on-sale peak (`P04` Moderate scale). Every other story in this feature builds on a placed order.

**Independent Test**: Place orders for an event's ticket types, check the totals and the remaining availability; let many attendees race for the last tickets and count what was sold.

**Acceptance Scenarios**:

1. **Given** a ticket type "General admission" at 25.00 EUR with 100 available tickets, **When** an attendee orders 3, **Then** an order "awaiting payment" is created with a total of 75.00 EUR and the time its hold ends, and the ticket type has 97 available tickets.
2. **Given** a ticket type with 2 available tickets, **When** an attendee orders 3, **Then** the response is the "not enough tickets" error stating that 2 remain, and nothing is held.
3. **Given** 10 available tickets and 50 attendees each ordering 1 at the same moment, **When** all requests finish, **Then** exactly 10 orders are placed, the other 40 get the "not enough tickets" error, and 0 tickets are oversold.
4. **Given** an order with lines for two ticket types where only one has enough tickets, **When** the attendee places it, **Then** the whole order is refused and nothing is held for either type.
5. **Given** a ticket type whose sales period has not started or has ended, or an event that has ended or been deleted, **When** an attendee orders it, **Then** the response is a validation error saying the tickets are not on sale, and nothing is held.
6. **Given** an order awaiting payment whose hold has ended, **When** anyone looks at the ticket type's availability, **Then** the order's tickets count as available again and the order shows as "expired".
7. **Given** an order for 11 tickets (above the per-order maximum of 10), or a line with quantity 0, or the same ticket type on two lines, **When** the attendee places it, **Then** the response is a validation error listing each problem.

---

### User Story 2 - A repeated purchase request never buys twice (Priority: P1)

An attendee's app sends a purchase request with a request key. If the connection drops and the app sends the same request again with the same key, the attendee gets the same order back instead of a second order. The same protection covers payment.

**Why this priority**: Purchase and payment are the operations where a duplicate costs the attendee money and the organizer tickets. The project requires request keys on exactly these operations (`API07.IDEM`, `API-10`).

**Independent Test**: Send the same purchase and payment requests twice with the same key, then with the same key and a different body, then twice at the same moment; check that only one order and one charge exist.

**Acceptance Scenarios**:

1. **Given** a purchase request with key K that succeeded, **When** the same attendee sends the same request with key K again within 24 hours, **Then** the response is identical to the first (same order, same status code) and no second order or hold is created.
2. **Given** a purchase request with key K that was refused with "not enough tickets", **When** it is repeated with key K, **Then** the same refusal is returned, even if tickets have become available since.
3. **Given** key K already used for one purchase request, **When** the same attendee sends a different request body with key K, **Then** the response is "unprocessable" and nothing is created.
4. **Given** two identical requests with key K sent at the same moment, **When** both arrive, **Then** one is processed and the other gets "conflict", and exactly one order exists.
5. **Given** a purchase, payment or refund request without a request key, **When** it is sent, **Then** the response is a validation error saying the key is required.
6. **Given** key K used by attendee A, **When** attendee B sends a request with key K, **Then** B's request is processed as new; keys of different attendees never collide.
7. **Given** a payment request with key P that succeeded, **When** it is repeated with key P, **Then** the stored result is returned and the attendee is not charged again.

---

### User Story 3 - An attendee pays in the sandbox and receives tickets (Priority: P1)

While the hold is running, the attendee pays the order total through the payment provider's sandbox. When the payment succeeds, the order becomes "paid" and one ticket with a unique code is issued for each admission. When the payment is declined, the attendee can try again until the hold ends. The attendee's app enters the card details directly with the provider, which returns a one-time payment token; the app sends that token to the service, which charges it and answers at once. Hosted payment pages and provider notifications are not used.

**Why this priority**: Without payment no ticket is ever sold, and the product handles financial data (`SEC02`): the payment path must be correct and must never store card data.

**Independent Test**: Pay orders in the sandbox with a successful, a declined and a slow or failing provider response; check order status, tickets issued and that no card data is stored.

**Acceptance Scenarios**:

1. **Given** an order awaiting payment with a running hold, **When** the attendee pays with a sandbox payment method that succeeds, **Then** the order becomes "paid", the amount charged equals the order total in the order's currency, one ticket per admission is issued with a unique code, and the held tickets count as sold.
2. **Given** an order awaiting payment, **When** the sandbox declines the payment, **Then** the response says the payment was declined with the provider's reason in plain words, the order stays "awaiting payment" with its hold unchanged, and the attendee may pay again with a new request key.
3. **Given** the payment provider does not answer in time or is unavailable, **When** the attendee pays, **Then** the response says the payment could not be completed and may be retried, the order is not marked paid, and a later retry never results in two charges.
4. **Given** an order whose hold has ended, that is cancelled, paid or refunded, or whose event has been deleted, **When** the attendee pays it, **Then** the response is a validation error saying the order cannot be paid, and no charge is made.
5. **Given** a payment that started before the hold ended, **When** it succeeds after the hold ended, **Then** the order becomes "paid" and its tickets stay reserved for it; they were never released to another buyer.
6. **Given** any payment, **When** it is processed, **Then** no card number, security code or expiry date is stored or written to the logs; only the provider's payment reference, amount, currency, outcome and time are kept.
7. **Given** an order awaiting payment, **When** the attendee cancels it, **Then** it becomes "cancelled", its tickets become available again at once, and it can no longer be paid.

---

### User Story 4 - Attendees see their orders and tickets (Priority: P2)

An attendee lists their own orders, newest first, and opens one to see its lines, total, status, payment outcome and, for a paid order, its tickets and their codes.

**Why this priority**: Attendees need their tickets to get in. The storefront (feature 009) and check-in (feature 006) depend on this data, but the purchase itself works without it.

**Independent Test**: As two different attendees, place and pay orders, then list and open orders; check that each attendee sees only their own.

**Acceptance Scenarios**:

1. **Given** an attendee with three orders, **When** they list their orders, **Then** they see exactly those three, newest first, page by page with paging information.
2. **Given** a paid order, **When** its attendee opens it, **Then** they see each line with ticket type name, unit price, quantity and line total, the order total, status, and every ticket with its code.
3. **Given** another attendee's order, **When** an attendee asks for it, **Then** the response is "not found".

---

### User Story 5 - Organizers see their orders and refund them (Priority: P2)

An organizer user lists their organizer's orders, filters them by event, status and time, and opens an order to see the buyer, lines, payment and tickets. An organizer administrator can refund a paid order in full: the money is returned through the provider sandbox, the tickets are voided, and the refund leaves a permanent audit record. Selling also changes what may be done to ticket types and events that already have orders.

**Why this priority**: Organizers must be able to answer "who bought what" and to fix mistakes. Refunds are named in the project's audit requirement (`SEC04`, `SEC-07`). Only full refunds of a paid order are offered; partial refunds are out of scope.

**Independent Test**: As organizer users with different roles, list, filter and open orders, refund a paid order, then check the order, its tickets, the availability and the audit trail; check that another organizer's orders cannot be reached.

**Acceptance Scenarios**:

1. **Given** orders for several events, **When** an organizer user with "view orders" lists orders filtered by one event and status "paid", **Then** only that organizer's paid orders for that event are returned, newest first, page by page.
2. **Given** a paid order, **When** an organizer administrator refunds it, **Then** the full total is returned through the provider sandbox, the order becomes "refunded", all its tickets become "void", its tickets become available again, and exactly one "order refunded" audit record is written with the amount, the actor, the time and the correlation identifier.
3. **Given** an order that is not paid, or already refunded, **When** an organizer administrator refunds it, **Then** the response is a validation error and nothing changes.
4. **Given** a ticket type with 40 tickets sold or held, **When** an organizer user lowers its quantity offered to 30, deletes it, or changes its currency, **Then** the response is a validation error saying tickets have been sold, and nothing changes. Raising the quantity, renaming it or changing its price is still allowed and does not change existing orders.
5. **Given** an event with paid orders, **When** an organizer user deletes it, **Then** the response is "conflict" saying the event has sold tickets, and the event is kept.
6. **Given** another organizer's order, **When** an organizer user fetches, lists or refunds it, **Then** the response is "not found".
7. **Given** a paid order, **When** two organizer administrators refund it at the same moment with different request keys, **Then** one refund succeeds, the other gets "conflict" (or the "already refunded" validation error if it arrives after the first finished), and the provider records exactly one refund. Repeating the successful request with the same key returns the stored result.

---

### Edge Cases

- An order with a total of 0 (only free tickets) is "paid" as soon as it is placed and gets its tickets in the same response. It has no hold, cannot be paid or cancelled, and its refund does not call the provider (FR-331). An order mixing free and paid tickets has a total above 0 and is paid normally.
- Ticket prices are copied onto the order when it is placed. A later price change never changes an existing order's total.
- All lines of an order belong to the same event and so share one currency (feature 003 keeps one currency per event). Lines for ticket types of different events are refused with a validation error.
- An order whose hold has ended is "expired" from that moment, even if no one has looked at it yet. Availability, listings and payment all treat it as expired. (Feature 005 may add background clean-up; correctness does not depend on it.)
- A hold ends at a fixed moment set when the order is placed; paying, failed payment attempts and looking at the order do not extend it.
- A declined payment is not an error of the service: the order stays payable until the hold ends. After 5 declined attempts on one order, further attempts are refused with a validation error, and the attendee places a new order.
- A payment whose outcome is unknown (the provider did not answer) is checked with the provider before the order is reported as paid or not; a retry with the same request key never charges twice.
- If the hold ends while a payment's outcome is unknown, the order's tickets stay kept for it for an extra period (default 10 minutes after the hold end, configurable), during which the service asks the provider for the outcome. Confirmed → the order becomes "paid". No charge, or the extra period ends without a confirmed charge → the order is "expired" and its tickets become available. The order cannot be cancelled or paid again during this time.
- An event that ends while an order awaits payment: the order can still be paid until its hold ends, because the price and tickets were fixed when it was placed. An event that is deleted while an order awaits payment: the order can no longer be paid (deleting is refused while a payment is in progress).
- A charge that the provider confirms only after the extra period ended is refunded automatically; the order stays "expired".
- Cancelling an order that is already expired, cancelled, paid or refunded is refused with a validation error; cancelling is not a refund.
- Request keys are kept for 24 hours. After that the same key counts as new.
- Request keys are 1 to 100 characters; anything else is a validation error.
- A request refused before it is processed (not authenticated, forbidden, rate limited) does not use up its request key.
- Ticket codes are unique across the whole service, cannot be guessed from other codes, and contain no personal data.
- A refund that the provider declines leaves the order "paid" with its tickets valid, writes no "refunded" audit record, and returns an error the organizer can retry.
- A ticket type's availability is never negative and never more than its quantity offered, including during races between purchases, cancellations, expiries and quantity changes.
- An event whose venue capacity rule (feature 003) is satisfied stays satisfied: selling tickets does not change tickets offered.
- An order list page beyond the last page returns an empty list with correct paging information.

## Requirements *(mandatory)*

### Functional Requirements

**Placing orders**

- **FR-301**: Attendees MUST be able to place an order for one event, with 1 to 10 lines, each naming a different ticket type of that event and a quantity of at least 1. The total number of tickets in one order MUST NOT exceed 10 (configurable per service). The order MUST also record the buyer's name (1–200 characters) and email address, used only for this order.
- **FR-302**: An order MUST be accepted only if every ticket type is on sale at that moment: its event is not deleted and has not ended, and the moment is within the ticket type's sales period (feature 003 defaults apply when no period is set). Otherwise the order MUST be refused with a validation error naming the event (when the event is unknown, deleted or ended) or the ticket type (when it is not part of the event or outside its sales period).
- **FR-303**: An order MUST be accepted only if every line's quantity is available. Otherwise the whole order MUST be refused with the "not enough tickets" error stating, for each short ticket type, how many remain; nothing is held.
- **FR-304**: The number of tickets sold plus held for a ticket type MUST never exceed its quantity offered, including when many attendees order, pay, cancel or let holds expire for the same ticket type at the same moment. A request that loses such a race MUST get the same "not enough tickets" error it would get without the race, never "conflict" or an unexpected failure.
- **FR-305**: An order with a total above 0, once placed, MUST have status "awaiting payment", a hold ending a configured time after placement (default 15 minutes), each line's unit price copied from the ticket type at that moment, each line's total, the order total and the event's currency.
- **FR-331**: An order whose total is 0 (only free tickets) MUST skip payment: placing it MUST, in one all-or-nothing step, mark it "paid", issue one ticket per admission and write both the "placed" and the "paid" audit records, with no hold and no call to the payment provider. Its tickets count as sold at once. Refunding such an order MUST follow FR-320 without calling the provider.
- **FR-306**: An order awaiting payment whose hold has ended MUST be treated everywhere as "expired" from that moment: its tickets count as available, it cannot be paid, and it is shown as "expired". The only exception is an order with a payment whose outcome is unknown (FR-314).
- **FR-307**: Attendees MUST be able to cancel their own order while it is awaiting payment; its tickets become available at once.

**Request keys (idempotency)**

- **FR-308**: Placing an order, paying an order and refunding an order MUST require a request key. A missing or malformed key MUST be refused with a validation error.
- **FR-309**: For 24 hours (configurable) after a request with a given key is processed, a request from the same caller with the same key and the same body MUST get the stored response (status and body) without being processed again; this includes stored refusals.
- **FR-310**: A request with a key already used by the same caller but a different body MUST be refused with "unprocessable". A request whose key is in use by a request still being processed MUST be refused with "conflict". Keys MUST be scoped to the caller and the organizer, so different callers never share them.

**Payment**

- **FR-311**: Attendees MUST be able to pay their own order awaiting payment through the payment provider, in this feature through its sandbox only. The amount charged MUST equal the order total, in the order's currency. Payment of an order that is expired, cancelled, paid or refunded, or whose event has been deleted, MUST be refused with a validation error, and no charge made.
- **FR-312**: A successful payment MUST, in one all-or-nothing step, mark the order "paid", record the payment, turn the held tickets into sold tickets and issue one ticket per admission. A payment that started while the hold was running MUST complete the order even if it finishes after the hold has ended.
- **FR-313**: A declined payment MUST leave the order awaiting payment with its hold unchanged and return the provider's reason in plain words. After 5 declined attempts (configurable) on one order, further payment attempts MUST be refused with a validation error.
- **FR-314**: When the provider is unavailable or does not answer in time, the service MUST NOT mark the order paid, MUST report that the payment can be retried, and MUST make sure no order is ever charged twice, including on retry and when the outcome was unknown. While a payment's outcome is unknown, the order's tickets MUST stay held, even past the hold end, for at most a configured extra period (default 10 minutes after the hold end), while the service asks the provider for the outcome. A confirmed charge MUST complete the order as in FR-312. If the provider reports no charge, or the extra period ends without a confirmed charge, the order MUST become "expired" and its tickets available again. A charge the provider confirms after the order expired MUST be refunded automatically in full; the order stays "expired" and gets no tickets.
- **FR-315**: The service MUST NOT receive, store or log card numbers, security codes or expiry dates. It MUST keep for each payment attempt only: the provider's reference, amount, currency, outcome, decline reason if any, and time.
- **FR-330**: A payment request MUST carry a one-time payment token issued by the provider to the attendee's app. The service MUST charge that token for the order total and return the outcome in the same response. A token that the provider rejects as invalid, expired or already used MUST produce a validation error and no charge.
- **FR-316**: The payment provider's address and credentials MUST come from configuration, and development and automated tests MUST be able to run against a simulated provider that can succeed, decline, be slow and be unavailable on demand.

**Tickets and order views**

- **FR-317**: Each ticket MUST have a unique code that is unguessable, contains no personal data, and identifies the ticket, its order, ticket type and event. A ticket MUST have status "valid" or "void".
- **FR-318**: Attendees MUST be able to list their own orders (newest first, ties broken by identifier, default page size 20, maximum 100, paging information in `meta`) and fetch one of their orders with its lines, totals, status, hold end, payment outcome and, when paid, its tickets. Another attendee's order MUST behave as "not found".
- **FR-319**: Organizer users with "view orders" MUST be able to list their organizer's orders page by page (newest first by default; sortable by placed time or total, ascending or descending; ties broken by identifier) with filters by event, ticket type, status, buyer email and placed time range, and fetch one order with buyer name and email, lines, payments and tickets. Any other filter or sort field MUST be rejected with a validation error.

**Refunds and rules on sold tickets**

- **FR-320**: Organizer users with "refund orders" MUST be able to refund a paid order in full. A successful refund MUST, in one all-or-nothing step with its audit record, mark the order "refunded", void all its tickets and make them available again. A refund of an order that is not paid MUST be refused with a validation error. A refund declined by the provider MUST leave the order and tickets unchanged. Only one refund of an order MUST be in progress at a time, whoever sends it: a second refund request for the same order while one is running MUST be refused with "conflict", and one after the order is refunded with a validation error saying it is already refunded. The provider MUST be asked for at most one successful refund per order.
- **FR-321**: Once a ticket type has tickets sold or held, lowering its quantity offered below that number, changing its currency or deleting it MUST be refused with a validation error. Deleting an event with paid, non-refunded orders, or with an order whose payment is in progress or has an unknown outcome, MUST be refused with "conflict". Other feature 003 rules stay unchanged.

**Permissions**

- **FR-322**: This feature MUST add the role "attendee" and the permissions "buy tickets", "view orders" and "refund orders" to the permission list and role table from feature 002:

  | Role | Buy tickets | View orders | Refund orders |
  |---|---|---|---|
  | Organizer administrator | No | Yes | Yes |
  | Event manager | No | Yes | No |
  | Door staff | No | No | No |
  | Attendee | Yes | No | No |

  "Buy tickets" covers placing, paying and cancelling orders and listing and fetching one's own orders, always restricted to orders whose attendee is the signed-in user. The attendee role MUST grant no feature 001–003 permission: attendees cannot view or change events, venues, ticket types or the audit trail through the organizer operations. The organizer still comes only from the verified credential.
- **FR-323**: The order of checks from feature 002 MUST apply to every new operation: authentication ("not authenticated"), then permission ("forbidden"), then ownership ("not found"). Automated tests MUST check all three for every new operation.
- **FR-324**: Placing and paying orders MUST have their own rate limit per caller, from configuration (default 10 requests per minute), in addition to the general limit.

**Audit trail and general**

- **FR-325**: Placing, paying, cancelling and refunding an order MUST each write one audit record (item type "order") in the same all-or-nothing step as the change, with the amount and currency, following the feature 002 audit rules. An order that expires MUST be recorded when the service first stores its expiry, with the system as actor. An automatic refund of a late-confirmed charge (FR-314) MUST be recorded when it succeeds, with the system as actor. Audit records MUST NOT contain the buyer's email address or any payment card data.
- **FR-326**: Orders MUST be soft-deleted only (project delete strategy); this feature offers no delete operation for orders. Order lines, payments and tickets MUST never be removed while their order exists.
- **FR-327**: Orders, payments and tickets MUST follow the reference pattern set by events: time-ordered identifiers, recorded created and updated time and actor, a version that changes on every save, dedicated response shapes, the standard success envelope and error format, versioned schema changes, and constraint violations reported as "conflict".
- **FR-328**: Buyer name and email address MUST be treated as personal data: masked in logs and never returned to another attendee or another organizer.
- **FR-329**: Development sample data MUST include orders in each status for the sample events, loadable repeatedly without duplicates, only in development and test environments.

### Key Entities

- **Order**: one attendee's purchase for one event. Attributes: identifier, organizer, event, attendee, buyer name and email, status (awaiting payment, paid, cancelled, expired, refunded), hold end, currency, total, version, created and updated time and actor. Soft-deleted only.
- **Order line**: a ticket type, quantity, unit price copied at placement, and line total.
- **Payment**: one attempt to charge or refund an order through the provider: kind (charge or refund), provider reference, amount, currency, outcome (pending while in progress, then succeeded, declined, failed or unknown), decline reason, time. Never card data.
- **Ticket**: one admission of a paid order: unique code, order, ticket type, event, status (valid, void). Checked in by feature 006.
- **Request key record**: the caller, key, a fingerprint of the request body, the stored response and its expiry, used to answer repeated requests.
- **Ticket type** (from feature 003): gains tickets sold and tickets held, from which availability follows.
- **Audit record** and **Permission** (from feature 002): gain the item type "order" and the permissions "view orders" and "refund orders".

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-301**: In automated tests with 200 simultaneous purchase attempts for the last 50 tickets of a ticket type, repeated 50 times, exactly 50 tickets are sold or held each time (0 oversold), and every refused attempt gets the "not enough tickets" error.
- **SC-302**: In automated tests, 100% of repeated purchase, payment and refund requests with the same key produce no second order, no second charge and no second refund, 100% of simultaneous refunds of one order produce exactly one refund, and 100% of keys reused with a different body are refused.
- **SC-303**: 100% of successful sandbox payments end with a paid order and exactly one ticket per admission; 0 declined or failed payments leave a paid order or a ticket.
- **SC-304**: 0 card numbers, security codes or expiry dates are found in stored data or logs after the full automated test run.
- **SC-305**: In automated tests with two organizers and two attendees, 0 orders are visible to, countable by, or changeable by another organizer or another attendee.
- **SC-306**: 100% of new operations are covered by automated tests for "not authenticated", "forbidden" and "someone else's order → not found".
- **SC-307**: 100% of placed, paid, cancelled and refunded orders have exactly one matching audit record, and 100% of refunds show the amount and the actor.
- **SC-308**: With 10,000 orders stored for one organizer, 95% of order placements (excluding time spent by the payment provider) and of order list and fetch requests complete in under 1 second on a developer machine.
- **SC-309**: An attendee can go from choosing tickets to holding valid tickets with 2 requests (place order, pay), or 1 request for an order with a total of 0, using only the API documentation page.

## Assumptions

- **General admission only** (as in feature 003). "Seat concurrency" means never selling more tickets of a ticket type than it offers; seat maps and reserved seats are out of scope.
- **One event per order**, so one currency per order. Cart-style orders across events are out of scope.
- **Hold of 15 minutes** and **10 tickets per order** are configurable defaults common in ticketing; per-attendee limits across orders are out of scope.
- **Prices exclude taxes and fees** (as in feature 003). Discounts, promo codes and service fees are out of scope.
- **Sandbox only.** No real payments are taken in this feature; switching to the provider's live environment is a configuration and approval step for later. Card details are handled by the provider, never by this service (`SEC02`).
- **Expiry is evaluated when needed**, not by a timer. Feature 005 (background workers) may add a clean-up job that records expiries; correctness does not depend on it.
- **No notifications.** Order confirmation emails are Phase 2 (`INT-06`); attendees see their tickets through the order view.
- **No QR images.** The ticket code is the content a later feature encodes as a QR code (feature 009); check-in is feature 006.
- **No public catalogue.** Browsing events and ticket types without signing in comes with the storefront (feature 009); attendees here are expected to know the event and ticket type identifiers.
- **Checklist items exercised**: `API-10` (idempotency on order creation, payment and refund), `INT-03` (payment provider behind an application interface with a fake for tests), `SEC-07` (refunds are a required audited action), plus `API-09`, `API-11`, `DAT-04`, `DAT-05`, `SEC-02`, `SEC-05`, `SEC-06` and `TST-04` for the new operations.
- **Attendees are per organizer.** An attendee's sign-in names one organizer, as for organizer users, so tenant isolation works unchanged; a marketplace-wide attendee account is out of scope.
- **Card entry happens in the provider's own component** in the attendee's app, so the service only ever sees a one-time token. Hosted payment pages, provider notifications and 3-D Secure challenges are out of scope.
- **Full refunds only.** Partial refunds and refunds by attendees themselves are out of scope.
- **Out of scope**: check-in (006), notifications and real-time availability (Phase 2), exchanges and transfers of tickets between attendees, waiting lists, and organizer-created orders (complimentary tickets).
