# Quickstart: Validate Events, Notifications and Live Updates

A run guide, not a tutorial. Contracts: [events](contracts/events.md), [notifications API](contracts/notifications-api.md),
[live hub](contracts/live-hub.md), [settings](contracts/settings.md), [telemetry](contracts/telemetry.md),
[operations tool](contracts/operations-cli.md). Data: [data-model.md](data-model.md).

## 0. Prerequisites

Docker running; `.env` copied from `.env.example`; the first-run steps of the README (user secret, a token from
`dotnet user-jwts`, see the README for the organizer administrator token). All commands from the repository root unless noted.

## 1. Everything off: the service is as before (SC-1208)

```bash
docker compose up -d
cd backend && dotnet run --project src/Acme.Ticketing.Api
```

Expected: startup log says nothing about messaging, notifications or live updates being on; `/health/ready` lists only the
database (and the cache if on); a purchase works as in feature 004; `GET /api/v1/notification-settings` returns the defaults
with `enabled: false` for an organizer without saved settings (the sample organizer's seeded settings show `enabled: true`); a SignalR connection to `/api/v1/live` returns 503 with problem type `live-updates-unavailable`.

## 2. Turn all three on, locally (FR-1233)

```bash
docker compose --profile messaging up -d          # rabbitmq + mailpit (redis is already up)
# .env.example sets, for a local run:
#   Messaging__Enabled=true  Messaging__Provider=RabbitMq  Messaging__RabbitMq__ConnectionString=amqp://acme:change-me@localhost:5672/
#   Notifications__Enabled=true  Notifications__Email__FromAddress=tickets@acme.test
#   Notifications__Email__Smtp__Host=localhost  Notifications__Email__Smtp__Port=1025  Notifications__Email__Smtp__Security=None
#   Notifications__Sms__Provider=Recording
#   Live__Enabled=true  Live__Backplane__Provider=None
cd backend && dotnet run --project src/Acme.Ticketing.Api
```

Expected: three start lines (messaging on, notifications on, live on, with provider names); `/health/ready` also lists
`messaging`, `notifications`, `live`, all `Healthy`; RabbitMQ UI at `http://localhost:15672` shows the exchange `acme.events`
and the queues `acme.q.notifications` and `acme.q.live-updates`; Mailpit UI is at `http://localhost:8025`.

A wrong combination stops start with a message naming the key: set `Live__Enabled=true` with `Messaging__Enabled=false` and
expect "`Live:Enabled` needs `Messaging:Enabled`" (FR-1230).

## 3. Organizer settings and an alert (Story 4, SC-1210)

With the organizer administrator token (the dev seeder already stored settings and an alert for the sample organizer; read
them first):

1. `GET /api/v1/notification-settings` → enabled, sender name, attendee email on.
2. `PUT /api/v1/alert-preferences/{userId}` with an `order-paid` subscription on `email` and an address.
3. `POST /api/v1/notification-messages` with `{ "channel": "email", "to": "me@example.test" }` → 202; open Mailpit: one test
   message arrives within a few seconds; `GET /api/v1/notification-messages` shows it `sent`.
4. Read the same with a token of another organizer: its own settings and messages only, never the sample organizer's (`GET /api/v1/alert-preferences/{userId}` of another organizer's user is 404); with the `event-manager` token: 403; without a token: 401.

## 4. A purchase to a confirmation, an alert and a live update (Stories 1, 2, 3)

1. Open a live subscriber (a SignalR client with the administrator token, for example the test helper in
   `tests/Acme.Ticketing.IntegrationTests/Live/LiveClient.cs`, or any SignalR client). Expect a `connected` message.
2. As an attendee, place and pay an order (the `.http` file has the calls).
3. Expect, within seconds:
   - the purchase and payment responses are the same as in step 1 of this guide;
   - Mailpit: one confirmation to the buyer's email and one alert to the administrator's address;
   - the subscriber: an `availability` message with the new sold and available counts and an `orders` message with
     `change: "paid"`; a door-staff subscriber gets `availability` only.
4. Check in the ticket: the administrator and door-staff subscribers get `check-ins` with the new count; a refused scan sends
   nothing.
5. In RabbitMQ UI both queues have no ready messages. `SELECT count(*) FROM outbox_messages WHERE published_at IS NULL` is 0.

## 5. Break it, and see it recover (SC-1203, SC-1204, SC-1209)

1. `docker compose stop mailpit`; pay another order. The response is the same success; the order is paid; the message is
   `retrying` in `GET /api/v1/notification-messages`; `/health/ready` shows `notifications` as `Degraded` and the service stays
   ready. `docker compose start mailpit`: the confirmation arrives once.
2. `docker compose stop rabbitmq`; pay and check in. Responses unchanged; `messaging` is `Degraded`;
   `messaging.outbox.pending` rises. `docker compose start rabbitmq`: the waiting events drain, the confirmation and live
   update arrive, nothing arrives twice.
3. Stop the service right after a payment returns and start it again: the confirmation still arrives (FR-1203).
4. Dead events: a consumer that keeps failing cannot be provoked by hand, so use the integration test that registers a failing
   consumer. It retries on the tiers, then `ticketing-ops events dead list` shows the row; fix the cause;
   `ticketing-ops events dead replay <id>`; the effect happens once.

## 6. Two copies (SC-1206)

Set `Live__Backplane__Provider=Redis` and its connection string (same Redis as the cache, separate setting; on a machine where `localhost` resolves to IPv6 first, use `127.0.0.1:<port>`, because a Compose Redis listens on IPv4 only), start two copies
on ports 5000 and 5001. Subscribe on 5001, pay on 5000: the update arrives on 5001 within 3 seconds; the confirmation is sent
once.

## 7. Run the automated suites

```bash
cd backend
dotnet test -c Release --filter "Category!=Performance" --collect:"XPlat Code Coverage" --results-directory TestResults
# the three switch modes of the whole existing suite (SC-1208, SC-1209), as for the cache in feature 011:
Messaging__Enabled=true Notifications__Enabled=true Live__Enabled=true dotnet test -c Release --filter "Category!=Performance"
dotnet test tests/Acme.Ticketing.IntegrationTests -c Release --filter "Category=Performance"   # SC-1201 soak, SC-1203, SC-1206, local only
```

Expected: all pass; Domain + Application line coverage at least 80 %; `dotnet format --verify-no-changes` clean; 0 build
warnings. The performance and soak results are copied into `docs/compliance-report.md` with the date and machine class.
