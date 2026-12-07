# 0028. Live updates: SignalR groups by update kind and a Redis backplane

- Status: Accepted
- Date: 2026-12-06
- Feature: 012-messaging-notifications-realtime
- Related: R129–R132, R137; INT-07, SEC-01, SEC-06, OBS-04; FR-1223–FR-1229; SC-1206, SC-1207

## Context

Organizer and door screens should show sales and attendance as they change, without polling, and without any way for one organizer's
screen to receive another's data or for a role to receive what it may not read. More than one copy runs, so a push from one copy must reach
a connection held by another.

## Decision

- **A push-only SignalR hub** `LiveHub` at `/api/v1/live`, mapped only when `Live:Enabled`. It authenticates with the same JWT as the REST API
  and the active-organizer requirement; anonymous, expired, suspended or live-permission-less callers get the usual 401 or 403 before a
  connection exists. It has **no client-callable method**: screens only listen.
- **Groups by update kind, built on the server.** On connect the hub reads tenant and roles from the validated claims, derives the
  permissions with `RolePermissions.For` and joins the connection to one group per kind it may read (`availability`, `orders`, `check-ins`,
  `event-changes`) plus `all` for `resync`. Names are `t:<tenant>:<kind>`, built only by `LiveKinds.Group` and `LiveKinds.AllGroup`
  (architecture tests pin this), and the sender addresses a group, so separation happens before anything leaves the service. `event-changes`
  needs `events:write` because door staff hold `events:read` and receive attendance and availability only.
- **Figures are read when the consumer runs.** `LiveUpdateConsumer` (ADR 0026) reads live (uncached) counts and sends identifiers and counts
  with an `asOf` time. A coalescer keeps the newest update per `(tenant, kind, event, ticket type)` for `1000 / MaxUpdatesPerSecondPerSubscriber`
  ms. A payload over `Live:MaxUpdateBytes` becomes a `resync`.
- **Gaps are healed by reload, not replay.** The hub sends `connected` on every connect and reconnect ("reload now"); after a drop or failed
  send the consumer sends one `resync` to the organizer once sending works again. Missed updates are never replayed.
- **One shared queue and the Redis backplane.** One copy handles each event (exactly once by `consumed_messages`) and sends through
  `Microsoft.AspNetCore.SignalR.StackExchangeRedis`, which delivers the group message to connections on every copy. `Live:Backplane:Provider`
  is `Redis` (a secret connection string, channel prefix `acme-live`, pub/sub only) or `None` (single copy, warned at start). It shares no key or
  setting with the feature 011 cache. The Redis package and hub types live only in Api; the one place that builds Redis client options is
  `Api.Live.LiveSetup`, the narrow exception in the architecture test.
- **Limits and slow subscribers.** Per-copy caps per user (5) and per organizer (200), keep-alive and client timeouts, small buffers, a send
  timeout, and the rule that sending never waits for one subscriber.
- **Token transport.** The header path is guaranteed; an `access_token` query string is accepted only with `Live:AllowQueryStringToken` (default
  off), because tokens in URLs reach access logs. Both names are masked in logs.

## Alternatives considered

- **Server-Sent Events only.** B07 names SignalR and WebSocket.
- **Subscribing per event with a client-chosen identifier.** Gives the client a way to probe identifiers; updates carry `eventId`, so a screen filters locally.
- **Client-supplied tenant or group names.** Forbidden by FR-1224.
- **A queue per copy without a backplane.** INT-07 requires a backplane for more than one copy, and per-copy queues break the one idempotency rule.
- **Replaying missed updates.** A store of per-subscriber history for what a reload answers in one call.
- **Sending personal detail in the push.** Names, emails and ticket codes stay out of every payload (FR-1225).

## Consequences

- A connection of organizer A is never in a group of organizer B; the isolation test (`CrossCapabilityIsolationTests`) runs five organizers with mixed roles.
- A broker or Redis outage never affects a business action; the screens keep working by refresh (a 503 `live-updates-unavailable` when off).
- Frontend features 008 and 010 use the contract in `docs/live-updates.md`: reload on `connected` and `resync`, ignore updates older than the figures shown.
- p95 across two copies was 366 ms for a paid order and 317 ms for an admitted ticket (`specs/012-messaging-notifications-realtime/live-latency-results.md`).

## Residual risks

- **Best effort** (R140.3): a crash between the consumed record and the push loses one update; the client recovers by `resync` or reload.
- **Per-copy connection limits** (R140.4): the organizer cap is `limit x copies`.
- **Slow subscribers under the backplane are measured, not assumed** (R140.5); if a stalled subscriber ever delays others, the fix is a bounded
  channel in front of the hub's send, not a change to this design.
