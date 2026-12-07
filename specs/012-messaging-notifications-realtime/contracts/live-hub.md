# Contract: Live updates (SignalR hub)

Covers FR-1223 to FR-1229 and INT-07. The hub is not part of the OpenAPI document (it is not REST); this file is its contract
and the one frontend features 008 and 010 read.

## Endpoint

`/api/v1/live` (SignalR negotiate and transports). Mapped only when `Live:Enabled` is true.

| State | Result |
|---|---|
| Live off, authenticated caller | 503 ProblemDetails, type `live-updates-unavailable`; every screen keeps working by refresh |
| No token, expired token, wrong audience | 401 problem (the usual one) |
| Suspended organizer, or a role with no live permission | 403 problem (the usual one) |
| Over the connection limits (`MaxConnectionsPerUser`, `MaxConnectionsPerOrganizer`) on this copy | connection aborted right after connect; counted as `live.subscribers.refused` |
| Valid | connected; group membership as below |

Authentication: `Authorization: Bearer <token>` (the same JWT as the REST API). The tenant comes only from the token's tenant
claim; a tenant, group or event identifier in the URL, query or a message from the client is never read. `access_token` in the
query string is accepted only when `Live:AllowQueryStringToken` is true (default false). A connection is closed when its token
expires (`CloseOnAuthenticationExpiration`); the client reconnects with a fresh token.

## Client contract

The hub has no methods a client can call. The server sends these messages (method names are the update kinds):

| Method | Needs permission | Group | Payload |
|---|---|---|---|
| `connected` | any connection | the connection only | `{ serverTime }`; sent on every connect and reconnect: "reload current figures now" |
| `availability` | `ticket-types:read` | `t:<tenant>:availability` | `{ eventId, asOf, ticketTypes: [{ ticketTypeId, sold, held, available }] }` |
| `orders` | `orders:read` | `t:<tenant>:orders` | `{ eventId, asOf, orderId, change: "placed"\|"paid"\|"cancelled"\|"refunded"\|"expired", ticketCount }` |
| `check-ins` | `check-ins:read` | `t:<tenant>:check-ins` | `{ eventId, asOf, admitted }` (the event's attendance count) |
| `event-changes` | `events:write` | `t:<tenant>:event-changes` | `{ eventId, asOf, kinds: [...] }` |
| `resync` | any connection | `t:<tenant>:all` | `{ asOf }`: "updates may have been missed; reload" |

Which roles receive what (from the permission table, `RolePermissions`):

| Role | availability | orders | check-ins | event-changes |
|---|---|---|---|---|
| organizer-admin | yes | yes | yes | yes |
| event-manager | yes | yes | yes | yes |
| door-staff | yes | no | yes | no |
| attendee | no (refused at connect: no live permission) | no | no | no |

Rules for a screen:

1. Treat `asOf` as the freshness of the figures; ignore a message older than the figures already shown for the same
   `(kind, eventId, ticketTypeId)`.
2. On `connected` after a drop, and on `resync`, reload with the usual read calls (`GET /events/{id}/ticket-types`,
   `GET /events/{eventId}/attendance`, `GET /orders`); missed updates are never replayed (FR-1227).
3. Messages may be merged: a screen sees the latest figures within about 250 ms, not every step.
4. A payload never carries a name, email, phone, ticket code or any attendee detail (FR-1225); it is at most
   `Live:MaxUpdateBytes` (4096), else the server sends `resync` instead.

## Server rules

1. The sender addresses groups only; membership is decided at connect from the validated claims and
   `RolePermissions.For(roles)`. A connection of organizer A is never in a group of organizer B, and a group name is never
   built from client input (FR-1224).
2. `LiveUpdateConsumer` reads the figures when it handles the event (live figures, not cached, R137) and hands them to the
   coalescer, which keeps the newest update per `(tenant, kind, eventId, ticketTypeId)` for `1000 /
   MaxUpdatesPerSecondPerSubscriber` ms.
3. Sending never waits for a subscriber beyond `Live:SendTimeoutMilliseconds`; a timeout is a dropped update, counted, followed
   by a `resync` for that organizer once sending works again.
4. With `Live:Backplane:Provider=Redis`, a group message reaches connections on every copy; with `None` it reaches this copy
   only (logged at start).
5. When the organizer is suspended or deleted, waiting updates for it are dropped (spec edge case).

## Tests (SignalR client against the real app)

Per role: connects or is refused as in the table; receives exactly its kinds. Two organizers and five organizers with mixed
roles: nothing crosses (SC-1207). Anonymous, expired and suspended-organizer callers are refused. Two `ApiFactory` copies with
the Redis backplane: an update caused on copy A reaches a subscriber on copy B within 3 s at p95 (SC-1206). Off: 503 problem.
A stalled subscriber does not delay another (R132). No payload contains a forbidden field (a scan over every kind).
