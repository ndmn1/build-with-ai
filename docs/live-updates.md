# Live updates

For frontend developers (features 008 and 010) and operators. Organizer and door screens can receive sales, attendance and event changes as they happen over a SignalR hub. It is
push-only and best effort: every screen must still work by reloading, and a reload is how a client recovers from anything it missed.
Design: [ADR 0028](adr/0028-live-updates-signalr-groups-by-update-kind-and-a-redis-backplane.md). Needs events on ([messaging](operations/messaging.md)).

## Hub

| | |
|---|---|
| URL | `/api/v1/live` (SignalR negotiate and transports). Not part of the OpenAPI document. |
| Switch | `Live:Enabled` (default `false`). Off: an authenticated call gets `503` ProblemDetails of type `live-updates-unavailable`; the screens keep working by refresh. |
| Authentication | `Authorization: Bearer <token>`, the same JWT as the REST API. The tenant comes only from the token; a tenant, group or event ID in the URL, the query or a message is never read. |
| Browser WebSocket | cannot set a header. `access_token` in the query string is accepted only when `Live:AllowQueryStringToken` is `true` (default `false`, because tokens in URLs reach proxy logs). Otherwise reach the hub through the backend-for-frontend proxy over server-sent events or long polling. |
| Refusals | no or expired token: `401`; suspended organizer or a role with no live permission (an attendee): `403`; over the per-copy connection limits: closed right after connecting. |
| Lifetime | a connection ends when its token expires; reconnect with a fresh token. |

## Messages the server sends

The hub has no method a client can call. Method names are the update kinds. Every payload carries identifiers and counts only: never a name, email, phone or ticket code, and at most
`Live:MaxUpdateBytes` (4 096; larger becomes `resync`).

| Method | Needs permission | Payload |
|---|---|---|
| `connected` | any connection | `{ serverTime }`: sent on every connect and reconnect, meaning "reload the current figures now" |
| `availability` | `ticket-types:read` | `{ eventId, asOf, ticketTypes: [{ ticketTypeId, sold, held, available }] }` |
| `orders` | `orders:read` | `{ eventId, asOf, orderId, change: "placed"\|"paid"\|"cancelled"\|"refunded"\|"expired", ticketCount }` |
| `check-ins` | `check-ins:read` | `{ eventId, asOf, admitted }`: the event's attendance count |
| `event-changes` | `events:write` | `{ eventId, asOf, kinds: [...] }` (`title`, `dates`, `status`, `venue`, `price`, `capacity`) |
| `resync` | any connection | `{ asOf }`: updates may have been missed; reload |

| Role | availability | orders | check-ins | event-changes |
|---|---|---|---|---|
| organizer-admin | yes | yes | yes | yes |
| event-manager | yes | yes | yes | yes |
| door-staff | yes | no | yes | no |
| attendee | refused at connect | no | no | no |

`event-changes` needs `events:write` because door staff hold `events:read` but receive attendance and availability only.

## Reconnect and resync rule

1. Treat `asOf` as the freshness of the figures. Ignore a message older than the figures already on screen for the same `(kind, eventId, ticketTypeId)`.
2. On `connected` after a drop, and on `resync`, **reload with the usual read calls**: `GET /events/{id}/ticket-types`, `GET /events/{eventId}/attendance`, `GET /orders`. Missed updates are never replayed.
3. Updates are merged: a screen sees the latest figures within about 250 ms (`Live:MaxUpdatesPerSecondPerSubscriber`, 4 a second), not every step.
4. Reconnect with a growing delay and a fresh token; use the SignalR client's automatic reconnect, then act on `connected`.
5. The server sends `resync` to an organizer after it dropped or failed an update and sending works again.

How a client reloads: keep the screen's figures in one store keyed by event; on `availability`, `orders` or `check-ins` merge the payload into it if its `asOf` is newer; on `connected` and `resync` refetch the three read calls
and replace the store.

## Groups and isolation

A connection joins one group per kind its roles may read plus `all` (for `resync`). Names are `t:<tenantId>:<kind>` and `t:<tenantId>:all`, built only by `LiveKinds.Group` and `LiveKinds.AllGroup` from the validated tenant claim; the sender addresses
groups, so nothing leaves the service for another organizer's group. Architecture tests pin this (`LiveGroupNameTests`) and `CrossCapabilityIsolationTests` runs five organizers with mixed roles at once.

## Operations

| Setting | Default | Meaning |
|---|---|---|
| `Live:Backplane:Provider` | `None` | `Redis` shares group messages between copies; `None` reaches this copy only (warning at start) |
| `Live:Backplane:ConnectionString` | none | secret, required for `Redis`; channel prefix `acme-live`, pub/sub only; separate from the read cache's Redis settings ([secrets](operations/secrets.md)) |
| `Live:MaxConnectionsPerUser` / `PerOrganizer` | 5 / 200 | **per copy**: with several copies the organizer cap is the limit times the copies |
| `Live:KeepAliveSeconds` / `ClientTimeoutSeconds` | 15 / 45 | dead sockets are closed |
| `Live:SendTimeoutMilliseconds`, `Live:BufferBytes` | 2 000 / 65 536 | a stalled subscriber fills a small buffer and never delays the others |

`/health/ready` shows `live` as `Degraded` while the backplane is unreachable. A Redis outage drops pushes (counted as `live.updates.dropped`, reason `backplane`) and sends one `resync` when it returns; business actions are not affected.
Meter `Acme.Ticketing.Live`: `live.subscribers`, `live.subscribers.refused`, `live.updates.sent`, `live.updates.dropped`, `live.updates.coalesced`. Measured latency across two copies: p95 366 ms for a paid order and 317 ms for an
admitted ticket (`specs/012-messaging-notifications-realtime/live-latency-results.md`).
