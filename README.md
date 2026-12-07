# Acme.Ticketing API

Backend API for **Acme.Ticketing**, a multi-tenant event ticketing service. Organizers create events
and sell tickets, attendees buy them, and door staff check attendees in.

The API is an ASP.NET Core 10 Web API built with Clean Architecture. Feature 001 provides the
foundation (settings, error format, logging, tracing, health, CI, container image) and **Events**,
the reference create/read/list/update/delete resource. Feature 002 adds sign-in, organizer isolation,
permissions and the audit trail; feature 003 adds **Venues**, an optional venue per event and
**Ticket types** per event, with the venue capacity enforced under concurrency; feature 004 adds **Orders**
(idempotent purchase, seat holds, payment through a sandbox provider); feature 005 adds the background
jobs that expire orders, settle payments and purge idempotency keys; feature 006 adds **Check-in**; feature
007 closes the documentation and the compliance report; feature 011 adds an optional Redis read cache; feature 012 adds domain events with an outbox and a
RabbitMQ broker, email and SMS notifications, live updates over SignalR with a Redis backplane, and an operations tool for dead events (each is off until switched on).

The backend lives in [`backend/`](backend). The frontend apps (organizer portal, storefront, check-in)
will live in `web/` from feature 008. Shared files stay at the root: `docker-compose.yml`,
`.env.example`, `.github/`, `docs/` and `specs/`.

Specifications live in [`specs/`](specs/). The prompts, rules and skills given to the AI, and the steps to regenerate the code, are in
[docs/AI-USAGE.md](docs/AI-USAGE.md). The decisions behind the code are in
[configuration.md](configuration.md), [backend-scaffold-checklist.md](backend-scaffold-checklist.md)
and [docs/architecture.md](docs/architecture.md). How each checklist item was met is in the
[compliance report](docs/compliance-report.md); where secrets live in a deployed environment is in
[docs/operations/secrets.md](docs/operations/secrets.md); where each cloud integration plugs in is in
[docs/integrations.md](docs/integrations.md). Events and the operations tool: [docs/operations/messaging.md](docs/operations/messaging.md);
notifications: [docs/operations/notifications.md](docs/operations/notifications.md); the live updates contract for frontends:
[docs/live-updates.md](docs/live-updates.md).

## Prerequisites

| Tool | Version | Notes |
|---|---|---|
| .NET SDK | 10.0 (feature band pinned in [backend/global.json](backend/global.json)) | `dotnet --list-sdks` must show a `10.0.x` SDK |
| Docker | Docker Desktop (Windows/macOS) or Docker Engine (Linux) | Runs PostgreSQL locally and the integration tests |
| Git | any recent version | |

## Getting started

From a fresh clone to a running, ready service:

```bash
git config core.hooksPath .githooks          # enables the commit-message check
cp .env.example .env                          # then set POSTGRES_PASSWORD and REDIS_PASSWORD in .env
docker compose up -d                          # starts PostgreSQL and Redis (the read cache, off unless you turn it on, see below)
                                              # docker compose --profile messaging up -d also starts RabbitMQ and Mailpit (see Events, notifications and live updates)
cd backend                                    # every dotnet command below runs from backend/
dotnet tool restore                           # dotnet-ef and reportgenerator

dotnet user-secrets set "Database:ConnectionString" \
  "Host=localhost;Port=5432;Database=acme_ticketing;Username=acme;Password=<from .env>;Timeout=5" \
  --project src/Acme.Ticketing.Api

dotnet run --project src/Acme.Ticketing.Api   # Development: applies migrations, seeds demo organizers, venues, events and ticket types
```

`Timeout=5` makes a lost database show up on `/health/ready` within seconds.

The read cache (venues, events, ticket types) is **off by default**. To use it locally, set the secret connection string
(same password as `REDIS_PASSWORD`) and switch it on; to switch it off again, set `Cache:Enabled` to `false` or remove the key:

```bash
dotnet user-secrets set "Cache:Redis:ConnectionString" "localhost:6379,password=<REDIS_PASSWORD from .env>,abortConnect=false" \
  --project src/Acme.Ticketing.Api
dotnet run --project src/Acme.Ticketing.Api --Cache:Enabled=true --Cache:Provider=Redis
```

To see a hit, read the same event twice and watch the `cache.hits` counter of the `Acme.Ticketing.Cache` meter, or look at the keys with
`docker compose exec redis redis-cli -a "$REDIS_PASSWORD" --no-auth-warning KEYS "*"` (keys start with the tenant ID; never log them).

| URL | What |
|---|---|
| <http://localhost:5080/health/live> | Liveness: `200 Healthy` while the process runs |
| <http://localhost:5080/health/ready> | Readiness: `200` when the database is reachable, `503` when not |
| <http://localhost:5080/swagger> | Swagger UI (Development, or `ApiDocs:Enabled=true`) |
| <http://localhost:5080/swagger/v1/swagger.json> | OpenAPI document for v1 |
| <http://localhost:5080/api/v1/events> | Events API |
| <http://localhost:5080/api/v1/venues> | Venues API |
| `http://localhost:5080/api/v1/events/{eventId}/ticket-types` | Ticket types of one event |

[backend/src/Acme.Ticketing.Api/Acme.Ticketing.Api.http](backend/src/Acme.Ticketing.Api/Acme.Ticketing.Api.http) has a
request for every endpoint and error case. Timestamps in query strings must be URL-encoded (`+` is `%2B`).

## Local credentials

Every `/api/v1` operation needs a JWT bearer token (`/health/*` and the Swagger page don't). Locally,
`dotnet user-jwts` (part of the .NET SDK) creates them: the first run writes a signing key to your own
user secrets, and `appsettings.Development.json` already names its issuer (`dotnet-user-jwts`) and the
audience (`acme-ticketing-api`). Signing keys are refused outside Development and Testing.

The first `dotnet user-jwts create` writes the signing key to your user secrets. A service that was already
running does not have it, so **restart the service after creating the first token** (otherwise every request
answers `401`).

From `backend/`, one token per role (organizer IDs are the development seed organizers):

```bash
DEFAULT=0193f1d2-0000-7000-8000-000000000001     # Default organizer (owns the sample events)
SECOND=0193f1d2-0000-7000-8000-000000000002      # Second demo organizer
SUSPENDED=0193f1d2-0000-7000-8000-000000000003   # Suspended demo organizer
jwt() { dotnet user-jwts create --project src/Acme.Ticketing.Api --audience acme-ticketing-api           --name "$1" --role "$2" --claim tenant_id="$3" --claim "name=$4" --valid-for 8h --output token; }
ADMIN=$(jwt ada organizer-admin $DEFAULT "Ada Lovelace")
MANAGER=$(jwt max event-manager $DEFAULT "Max Manager")
DOOR=$(jwt dora door-staff $DEFAULT "Dora Door")
OTHER=$(jwt bob organizer-admin $SECOND "Bob Other")
ATTENDEE=$(jwt ada-attendee attendee $DEFAULT "Ada Attendee")   # buys tickets for the default organizer's events

curl -H "Authorization: Bearer $ADMIN" http://localhost:5080/api/v1/events
```

In Swagger UI (<http://localhost:5080/swagger>) click **Authorize**, paste a token (without `Bearer `),
and "Try it out" sends it. In [Acme.Ticketing.Api.http](backend/src/Acme.Ticketing.Api/Acme.Ticketing.Api.http),
set `@token`.

The service reads these claims; their names are settings (`Identity:Claims:*`) because identity
providers name them differently. Email claims are never read.

| Purpose | Setting | Default claim | Rule |
|---|---|---|---|
| User identifier | `Identity:Claims:UserId` | `sub` (`--name`) | required, 1–100 characters; recorded as `createdBy` / `updatedBy` |
| Display name | `Identity:Claims:DisplayName` | `name` | optional |
| Organizer | `Identity:Claims:Tenant` | `tenant_id` | exactly one GUID on the organizer list |
| Roles | `Identity:Claims:Roles` | `role` (`--role`) | zero or more; unknown roles are ignored |

Each operation needs one permission; roles grant permissions (several roles give the union; a token
with no known role can do nothing). The table lives in code only in `RolePermissions`.

| Operation | Permission | `organizer-admin` | `event-manager` | `door-staff` | `attendee` |
|---|---|---|---|---|---|
| `GET /api/v1/events`, `GET /api/v1/events/{id}` | `events:read` | ✓ | ✓ | ✓ | |
| `POST /api/v1/events`, `PUT` / `DELETE /api/v1/events/{id}` | `events:write` | ✓ | ✓ | | |
| `GET /api/v1/venues`, `GET /api/v1/venues/{id}` | `venues:read` | ✓ | ✓ | ✓ | |
| `POST /api/v1/venues`, `PUT` / `DELETE /api/v1/venues/{id}` | `venues:write` | ✓ | ✓ | | |
| `GET /api/v1/events/{eventId}/ticket-types`, `GET …/ticket-types/{id}` | `ticket-types:read` | ✓ | ✓ | ✓ | |
| `POST …/ticket-types`, `PUT` / `DELETE …/ticket-types/{id}` | `ticket-types:write` | ✓ | ✓ | | |
| `GET /api/v1/audit-records` | `audit:read` | ✓ | | | |
| `GET /api/v1/orders`, `GET /api/v1/orders/{orderId}` | `orders:read` | ✓ | ✓ | | |
| `POST /api/v1/orders/{orderId}/refund` (needs `Idempotency-Key`) | `orders:refund` | ✓ | | | |
| `POST /api/v1/me/orders` (place), `GET /api/v1/me/orders`, `GET …/me/orders/{orderId}`, `POST …/pay`, `POST …/cancel` | `orders:buy` | | | | ✓ |
| `POST /api/v1/events/{eventId}/check-ins` (needs `Idempotency-Key`) | `check-ins:write` | ✓ | | ✓ | |
| `GET /api/v1/events/{eventId}/check-ins`, `GET …/attendance` | `check-ins:read` | ✓ | ✓ | ✓ | |
| `POST /api/v1/events/{eventId}/ticket-lookups` | `check-ins:write` or `check-ins:read` | ✓ | ✓ | ✓ | |

The `attendee` role has no feature 001–003 permission and only sees its own orders; another attendee's or organizer's order
is `404`. Placing, paying and refunding need an `Idempotency-Key` header (1–100 printable characters, new per user action): a
repeated request gets the stored response with `Idempotency-Replayed: true`, the same key with another body gets `422`, and
while the first request runs `409`. Placing and paying also count against the `purchase` rate limit. Payments use one-time
tokens only (no card data); locally the simulated provider accepts the sandbox tokens `tok_sandbox_success`,
`tok_sandbox_decline_insufficient_funds`, `tok_sandbox_decline_card_declined`, `tok_sandbox_invalid`, `tok_sandbox_slow` and
`tok_sandbox_unavailable` (`tok_sandbox_slow` really waits longer than the provider timeout before the call fails; see [the provider contract](specs/004-orders-purchase/contracts/payment-provider.md)).

### Check-in (feature 006)

Door staff check a ticket in by its code: `POST /api/v1/events/{eventId}/check-ins` with `{ "ticketCode": "…", "gate": "North door" }`
and an `Idempotency-Key`. The first valid scan of a ticket admits it (`201`); every other scan is refused and records nothing, with
a distinct problem `type`: `ticket-code-not-recognized` (`404`, the same for a malformed, unknown or another organizer's code),
and `check-in-not-open`, `ticket-for-different-event`, `ticket-already-checked-in` and `ticket-void` (`422`). Refusals are never
`409`, so a retry with the same key replays the same refusal. Check-in is open from `CheckIn:OpenBeforeStartMinutes` before the
event starts to `CheckIn:CloseAfterEndMinutes` after it ends (both edges included, judged by the server clock).
`GET …/check-ins` lists the history newest first with **cursor paging** (`cursor`, `pageSize` 1–100 default 20, filters `gate`,
`staffId`, `from`, `to`; `meta.nextCursor` is absent on the last page), `GET …/attendance` gives issued, checked in and not yet in
total and per ticket type, and `POST …/ticket-lookups` shows a ticket's state (`valid`, `void`, `checkedIn`) without changing
anything (it is a POST so the code stays out of URLs). No response or log ever has the full ticket code (logs keep four
characters), the buyer's name or email. Check-ins are never edited or deleted. Run only their tests with
`dotnet test tests/Acme.Ticketing.IntegrationTests -c Release --filter "FullyQualifiedName~CheckIns"` (the 100 000-scan race of
`CheckInConcurrencyTests` takes a few minutes). Design: [ADR 0022](docs/adr/0022-check-in-as-append-only-record.md),
[ADR 0023](docs/adr/0023-cursor-paging-and-refusal-statuses.md).

Refusals come in this order: no or invalid token → `401`; over the rate limit → `429`; missing
permission, or the organizer is unknown or suspended → `403` (before validation, so no `400`);
another organizer's item → `404`. Setting an event's `venueId` needs only `events:write`; a venue of
another organizer is reported like an unknown one (`400 errors.venueId` "Venue not found.").

## Build, test and checks

These are the commands CI runs ([.github/workflows/ci.yml](.github/workflows/ci.yml)), from `backend/`:

```bash
dotnet restore --locked-mode
dotnet format --verify-no-changes
dotnet build -c Release                                  # warnings are errors: must report 0 warnings
dotnet test -c Release --filter "Category!=Performance" --collect:"XPlat Code Coverage" --results-directory TestResults
dotnet reportgenerator -reports:"TestResults/**/coverage.cobertura.xml" -targetdir:coverage-report \
  -reporttypes:"Html;JsonSummary" -assemblyfilters:"+Acme.Ticketing.Domain;+Acme.Ticketing.Application"
dotnet ef migrations has-pending-model-changes --project src/Acme.Ticketing.Infrastructure --startup-project src/Acme.Ticketing.Api
docker build -f Dockerfile -t acme-ticketing-api:local ..            # context is the repository root
docker inspect --format '{{.Config.User}}' acme-ticketing-api:local   # must be a non-root user
```

CI fails below 80 % line coverage of Domain + Application (`backend/coverage-report/Summary.json`).

The performance test (10 000 events, p95 under 1 s) targets a developer machine and is excluded from CI.
Run it locally:

```bash
dotnet test tests/Acme.Ticketing.IntegrationTests -c Release --filter "Category=Performance" --logger "console;verbosity=normal"
```

Integration tests start PostgreSQL in Docker with Testcontainers, so Docker must be running.

### Migrations

```bash
dotnet ef migrations add <Name> --project src/Acme.Ticketing.Infrastructure --startup-project src/Acme.Ticketing.Api
dotnet ef database update --project src/Acme.Ticketing.Infrastructure --startup-project src/Acme.Ticketing.Api --connection "<connection string>"
dotnet ef migrations bundle --project src/Acme.Ticketing.Infrastructure --startup-project src/Acme.Ticketing.Api --output efbundle
```

Building a bundle restores the projects for your machine's runtime and records it in the
`packages.lock.json` files. Don't commit that change: run `git checkout -- "*packages.lock.json"`
afterwards, or the locked restore in CI and in the Dockerfile fails with `NU1004`.

Development applies pending migrations at startup (`Database:ApplyMigrationsOnStartup=true` in
`appsettings.Development.json`). Production refuses to start with that setting on: deployments run the
migration bundle instead.

## Logs and traces

Development writes readable text logs. Every other environment writes one JSON object per line with
`@t`, `@l`, `@m`, `TraceId`, `CorrelationId`, `Environment`, `Version` and `UserId`. The JSON comes
from a `Serilog.Expressions` template (`LoggingSetup.JsonTemplate`) instead of the compact JSON
formatter, because compact JSON leaves out `@l` for Information and every line needs a level. This line is
from the container image running with `ASPNETCORE_ENVIRONMENT=Staging`, after
`curl -H "X-Correlation-ID: demo-123" http://localhost:5081/api/v1/nope`:

```json
{"@t":"2026-11-29T14:45:34.4000642+00:00","@l":"Warning","@m":"Request GET /api/v1/nope failed with 404","TraceId":"0f5524dcfd54f8b0a7a2398b4f3c8a18","SpanId":"fb6275b82e918404","Method":"GET","Path":"/api/v1/nope","StatusCode":404,"EventId":{"Id":1471162523,"Name":"LogClientErrorResponse"},"SourceContext":"Acme.Ticketing.Api.Middleware.ErrorResponseLoggingMiddleware","RequestId":"0HNQE4TM8V1GI:00000001","RequestPath":"/api/v1/nope","ConnectionId":"0HNQE4TM8V1GI","CorrelationId":"demo-123","Environment":"Staging","Version":"0.1.0+ddce4142b5477ce3407cbbb40e3b02f9eca67945","UserId":"system"}
```

Each failed request has exactly one Warning (4xx) or Error (5xx) line plus one Information access
line, both with the same `CorrelationId`. Values of properties named in `Logging:Masking:PropertyNames`
are written as `***`. Request and response bodies are never logged.

To view traces locally:

```bash
docker compose --profile tracing up -d          # from the root: adds the Aspire dashboard (OTLP 4317, UI 18888)
cd backend
OpenTelemetry__OtlpEndpoint=http://localhost:4317 dotnet run --project src/Acme.Ticketing.Api
curl http://localhost:5080/api/v1/events/0193f1d2-5eed-7000-8000-000000000001
```

Open <http://localhost:18888>: the trace shows the HTTP server span with a child PostgreSQL span.
Without `OpenTelemetry:OtlpEndpoint` nothing is exported.

## Configuration

All settings are bound to typed options and validated at startup. A missing or invalid value stops the
service with a message that names the key. Environment variables use `__` as the separator
(`Database__ConnectionString`).

| Key | Default | Rules | Secret |
|---|---|---|---|
| `Database:Provider` | `PostgreSql` | only `PostgreSql` is supported | no |
| `Database:ConnectionString` | — (required) | non-empty | **yes**: user secrets locally, a secret store when deployed |
| `Database:ApplyMigrationsOnStartup` | `false` (`true` in Development) | must be `false` in Production | no |
| `Authentication:Schemes:Bearer:Authority` | — | absolute `https` URI of the identity provider; **required outside Development and Testing** | no |
| `Authentication:Schemes:Bearer:ValidAudiences` | `["acme-ticketing-api"]` | at least one non-empty value | no |
| `Authentication:Schemes:Bearer:ValidIssuer` | from the provider's metadata (`dotnet-user-jwts` in Development) | — | no |
| `Authentication:Schemes:Bearer:RequireHttpsMetadata` | `true` | must be `true` outside Development and Testing | no |
| `Authentication:Schemes:Bearer:SigningKeys` | — | **refused outside Development and Testing**; written by `dotnet user-jwts` | **yes**: user secrets only |
| `Identity:Claims:UserId` / `DisplayName` / `Tenant` / `Roles` | `sub` / `name` / `tenant_id` / `role` | non-empty claim names | no |
| `Identity:ClockSkewSeconds` | `60` | 0 – 300 | no |
| `RateLimiting:Authenticated:PermitLimit` / `WindowSeconds` | `100` / `60` | 1 – 100 000 / 1 – 3 600; per signed-in user | no |
| `RateLimiting:Anonymous:PermitLimit` / `WindowSeconds` | `30` / `60` | 1 – 100 000 / 1 – 3 600; per address, for no or a rejected credential | no |
| `RateLimiting:Purchase:PermitLimit` / `WindowSeconds` | `10` / `60` | ≥ 1; per signed-in user, on place and pay, on top of the global limit | no |
| `RateLimiting:CheckIn:PermitLimit` / `WindowSeconds` | `120` / `60` | ≥ 1; per signed-in user, on the check-in action only, on top of the global limit | no |
| `CheckIn:OpenBeforeStartMinutes` / `CloseAfterEndMinutes` | `240` / `240` | 0 – 10 080; how long before an event starts, and after it ends, tickets can be checked in | no |
| `Orders:HoldMinutes` / `PaymentGraceMinutes` | `15` / `10` | 1 – 120 / 1 – 60; how long an order holds its tickets, and the extra time while a payment outcome is unknown | no |
| `Orders:MaxTicketsPerOrder` / `MaxDeclinedPayments` | `10` / `5` | 1 – 100 / 1 – 20 | no |
| `Orders:StalePaymentSeconds` | `60` | 1 – 600 and greater than `Payments:TimeoutSeconds` | no |
| `Idempotency:RetentionHours` / `LeaseSeconds` | `24` / `120` | 1 – 168 / 1 – 3 600 and greater than `RequestLimits:TimeoutSeconds` + 2 × `Payments:TimeoutSeconds` | no |
| `Payments:Provider` | `Simulated` in Development and Testing; required elsewhere | `Http` or `Simulated`; `Simulated` is refused outside Development and Testing | no |
| `Payments:BaseUrl` | — | absolute `https` URL with `Http` (plain `http` only in Development) | no |
| `Payments:ApiKey` | — | required with `Http` | **yes**: user secrets (`dotnet user-secrets set Payments:ApiKey …`) locally, `Payments__ApiKey` from a secret store when deployed |
| `Payments:TimeoutSeconds` | `10` | 1 – 30 and less than `RequestLimits:TimeoutSeconds` | no |
| `Payments:SimulatedSlowDelayMilliseconds` | `Payments:TimeoutSeconds` + 1 s | 0 – 120 000; simulated provider only: how long `tok_sandbox_slow` waits before the call fails | no |
| `Payments:CircuitBreaker:FailureRatio` / `BreakDurationSeconds` / `MinimumThroughput` / `SamplingDurationSeconds` | `0.5` / `30` / `10` / `30` | ratio in (0, 1]; seconds ≥ 1; throughput ≥ 2 | no |
| `Cors:AllowedOrigins` | `[]` (no browser origin) | bare `http`/`https` origins (`https://portal.acme.example`, no path or trailing slash), or `*` | no |
| `Cors:AllowCredentials` | `false` | `true` together with `*` stops startup | no |
| `Cors:PreflightMaxAgeSeconds` | `600` | 0 – 86 400 | no |
| `RequestLimits:MaxRequestBodySizeBytes` | `1048576` | 1 024 – 104 857 600 | no |
| `RequestLimits:TimeoutSeconds` | `30` | 1 – 300 | no |
| `ApiDocs:Enabled` | `false` (docs are always on in Development) | — | no |
| `OpenTelemetry:OtlpEndpoint` | — (export off) | absolute http(s) URI | no |
| `OpenTelemetry:ServiceName` | `acme-ticketing-api` | non-empty | no |
| `HealthChecks:InternalNetworks` | `127.0.0.1/32`, `::1/128` | valid CIDR | no |
| `ForwardedHeaders:Enabled` | `false` | — | no |
| `ForwardedHeaders:KnownNetworks` | — | valid CIDR; required when `ForwardedHeaders:Enabled` is `true` (only these proxies may set the client address and scheme) | no |
| `HttpsRedirection:HttpsPort` | — | 1 – 65 535 | no |
| `Logging:Masking:PropertyNames` | Password, Secret, Token, Authorization, Cookie, Email, Phone, CardNumber, BuyerName, BuyerEmail, PaymentToken, TicketCode | — | no |
| `Serilog:*` | set in code | overrides allowed | no |

### Background jobs (feature 005)

Three jobs run inside the API: `order-expiry`, `payment-settlement` and `idempotency-purge`. Settings are in section `Jobs`
(defaults in `appsettings.json`; the full table, the log events, metrics and a stuck-order query are in
[docs/operations/jobs.md](docs/operations/jobs.md)).

| Key | Default | Valid values | Secret |
|---|---|---|---|
| `Jobs:Enabled` | `true` | `false` turns every job off in this copy | no |
| `Jobs:LeaseSeconds` | 120 | 10 – 3 600, and greater than `2 × Payments:TimeoutSeconds + 10` | no |
| `Jobs:RunRetryLimit` / `RunRetryBaseSeconds` | 3 / 2 | 0 – 10 / 1 – 60 | no |
| `Jobs:ItemBackoffBaseSeconds` / `ItemBackoffMaxSeconds` | 60 / 3 600 | 1 – 3 600 / base – 86 400 | no |
| `Jobs:ItemFailuresBeforeAlert` / `RunFailuresBeforeAlert` | 5 / 5 | 1 – 100 | no |
| `Jobs:ClockSkewToleranceSeconds` | 5 | 0 – 60 | no |
| `Jobs:OrderExpiry` / `PaymentSettlement` : `Enabled`, `IntervalSeconds`, `BatchSize` | true, 60, 200 | interval 5 – 86 400, batch 1 – 5 000 | no |
| `Jobs:IdempotencyPurge` : `Enabled`, `IntervalSeconds`, `BatchSize` | true, 900, 5 000 | batch 1 – 100 000 | no |

Run only the job tests with `dotnet test tests/Acme.Ticketing.IntegrationTests -c Release --filter "FullyQualifiedName~Jobs"`
(a few take several seconds because they run the real loop).

### Read cache (feature 011)

Settings are in section `Cache` (defaults in `appsettings.json`). With `Cache:Enabled=false` (the default) no other `Cache` key is read or
needed and the service behaves as before. Design: [ADR 0024](docs/adr/0024-read-cache-as-service-decorators-with-scope-tokens.md) and
[ADR 0025](docs/adr/0025-failure-and-recovery-of-the-read-cache.md). Metrics, logs and readiness are in
[specs/011-redis-cache/contracts/telemetry.md](specs/011-redis-cache/contracts/telemetry.md).

| Key | Default | Valid values | Secret |
|---|---|---|---|
| `Cache:Enabled` | `false` | `true` turns the cache on | no |
| `Cache:Provider` | `Redis` | `Redis`, or `Memory` (correct for one copy only; warns outside Development) | no |
| `Cache:TtlSeconds` | `300` | 1 – 86 400; how long a kept answer lives | no |
| `Cache:OperationTimeoutMilliseconds` | `200` | 10 – 5 000; the longest the service waits for the cache before reading the database | no |
| `Cache:EpochCheckSeconds` | `2` | 1 – 60; how often a copy re-reads the database epoch | no |
| `Cache:Breaker:FailuresBeforeOpen` / `OpenSeconds` | `5` / `15` | 1 – 100 / 1 – 600 | no |
| `Cache:Redis:ConnectionString` | — | required and parseable when enabled with `Redis`; the message names the key, never the value | **yes**: user secrets locally (`dotnet user-secrets set Cache:Redis:ConnectionString …`), `Cache__Redis__ConnectionString` from a secret store when deployed |

The integration suite can run with the cache on or on but unreachable: set `ACME_TEST_CACHE=redis` or `ACME_TEST_CACHE=unreachable`
(CI runs both). The cache performance test (`Category=Performance`, `CachePerformanceTests`) runs locally only.

### Events, notifications and live updates (feature 012)

Three sections, `Messaging`, `Notifications` and `Live`, each with an `Enabled` switch that defaults to `false`. While a switch is off, nothing else in its section is read or required and the service behaves as before.
`Notifications` and `Live` need `Messaging`. Design: [ADR 0026](docs/adr/0026-domain-events-through-an-entity-raised-outbox.md) to [ADR 0029](docs/adr/0029-an-operations-tool-for-dead-events.md). Full tables with every rule:
[specs/012-messaging-notifications-realtime/contracts/settings.md](specs/012-messaging-notifications-realtime/contracts/settings.md). Changes apply on restart.

**Local run.** `docker compose --profile messaging up -d` starts RabbitMQ (management UI <http://localhost:15672>) and Mailpit (mail UI <http://localhost:8025>); set `RABBITMQ_PASSWORD` in `.env`. Then:

```bash
dotnet user-secrets set "Messaging:RabbitMq:ConnectionString" "amqp://acme:<RABBITMQ_PASSWORD from .env>@localhost:5672/" --project src/Acme.Ticketing.Api
dotnet run --project src/Acme.Ticketing.Api --Messaging:Enabled=true --Live:Enabled=true   --Notifications:Enabled=true --Notifications:Email:FromAddress=tickets@acme.test   --Notifications:Email:Smtp:Host=localhost --Notifications:Email:Smtp:Port=1025 --Notifications:Email:Smtp:Security=None
```

(`.env.example` lists the same keys in environment form: `Notifications__Email__FromAddress` and so on.)

Without Docker, add `--Messaging:Provider=Memory` (one copy only). Open Mailpit after a paid order to read the confirmation. Dead events: `dotnet run --project src/Acme.Ticketing.Operations -- events dead list`
([docs/operations/messaging.md](docs/operations/messaging.md)).

| Key | Default | Valid values | Secret |
|---|---|---|---|
| `Messaging:Enabled` | `false` | master switch for events | no |
| `Messaging:Provider` | `RabbitMq` | `RabbitMq`, or `Memory` (one copy only; logged at start) | no |
| `Messaging:WorkersEnabled` | `true` | `false` makes this copy API-only (no relay, consumers or dispatcher) | no |
| `Messaging:RabbitMq:ConnectionString` | — | required with `RabbitMq`; `amqp://user:pass@host:5672/vhost` | **yes**: user secrets locally, `Messaging__RabbitMq__ConnectionString` from a secret store when deployed |
| `Messaging:RabbitMq:Prefetch` / `PublishTimeoutMilliseconds` | 16 / 5 000 | 1 – 500 / 100 – 60 000 | no |
| `Messaging:Outbox:PollIntervalMilliseconds` / `BatchSize` / `ClaimSeconds` | 500 / 100 / 60 | 100 – 60 000 / 1 – 1 000 / 10 – 600 and above the publish timeout | no |
| `Messaging:Outbox:BreakerFailures` / `BreakerOpenSeconds` | 5 / 15 | 1 – 100 / 1 – 600 | no |
| `Messaging:Outbox:LagWarnSeconds` / `RetentionDays` | 60 / 7 | 5 – 86 400 (readiness `Degraded` beyond it) / 1 – 365 | no |
| `Messaging:Consumers:MaxAttempts` / `RetryBaseSeconds` / `RetryMaxSeconds` | 5 / 10 / 600 | 1 – 20 / 1 – 3 600 / base – 86 400 | no |
| `Messaging:Consumers:ConsumedRetentionDays` / `DeadRetentionDays` | 14 / 90 | outbox retention – 365 / 1 – 3 650 | no |
| `Notifications:Enabled` | `false` | needs `Messaging:Enabled` | no |
| `Notifications:Email:Provider` / `Sms:Provider` | `Smtp` / `Recording` | `Smtp` or `Recording` / `Sns` or `Recording` | no |
| `Notifications:Email:FromAddress` | — | required and valid when on: the verified sender identity | no |
| `Notifications:Email:Smtp:Host` / `Port` / `Security` | — / 587 / `StartTls` | `None` (Mailpit, Development only), `StartTls`, `Tls` | no |
| `Notifications:Email:Smtp:Username` / `Password` | — | the password is required when a user name is set | password: **yes**: user secrets, `Notifications__Email__Smtp__Password` from a secret store |
| `Notifications:Sms:Sns:Region` / `ServiceUrl` | — | region required for `Sns`; credentials from the default AWS chain; `ServiceUrl` for an emulator | no |
| `Notifications:TemplatesPath` / `DefaultLanguage` | `templates` / `en` | a directory / a shipped language | no |
| `Notifications:MaxAttempts` / `RetryBaseSeconds` / `RetryMaxSeconds` / `MessageTtlHours` | 6 / 30 / 3 600 / 24 | 1 – 20 / 1 – 3 600 / base – 86 400 / 1 – 168 | no |
| `Notifications:PollIntervalMilliseconds` / `DispatchBatchSize` / `Concurrency` | 1 000 / 50 / 8 | 100 – 60 000 / 1 – 500 / 1 – 64 | no |
| `Notifications:ClaimSeconds` / `SendTimeoutSeconds` | 120 / 30 | claim above send timeout and at most 900 / 1 – 120 | no |
| `Notifications:BreakerFailures` / `BreakerOpenSeconds` | 5 / 30 | 1 – 100 / 1 – 600 | no |
| `Notifications:DailyCapPerOrganizer` / `RecordRetentionDays` / `MaxTicketsListed` | 1 000 / 30 / 20 | 1 – 1 000 000 / 1 – 365 / 1 – 200 | no |
| `Notifications:TestMessagesPerMinute` | 5 | 1 – 60; the `notification-test` rate-limit policy | no |
| `Live:Enabled` | `false` | needs `Messaging:Enabled` | no |
| `Live:Backplane:Provider` | `None` | `Redis` (several copies), or `None` (this copy only; warning at start) | no |
| `Live:Backplane:ConnectionString` | — | required with `Redis`; separate from the cache's Redis settings | **yes**: user secrets locally, `Live__Backplane__ConnectionString` from a secret store when deployed |
| `Live:AllowQueryStringToken` | `false` | accept `access_token` in the query (browser WebSocket) | no |
| `Live:MaxConnectionsPerUser` / `MaxConnectionsPerOrganizer` | 5 / 200 | 1 – 100 / 1 – 10 000; **per copy** | no |
| `Live:MaxUpdateBytes` / `MaxUpdatesPerSecondPerSubscriber` | 4 096 / 4 | 256 – 65 536 / 1 – 50 | no |
| `Live:SendTimeoutMilliseconds` / `KeepAliveSeconds` / `ClientTimeoutSeconds` / `BufferBytes` | 2 000 / 15 / 45 / 65 536 | 100 – 60 000 / 1 – 120 / twice the keep-alive – 600 / 4 096 – 1 048 576 | no |
| `Jobs:MessagingPurge` : `Enabled`, `IntervalSeconds`, `BatchSize` | true, 900, 5 000 | interval 5 – 86 400, batch 1 – 100 000 | no |

The whole integration suite can run in four switch modes: set `ACME_TEST_MESSAGING=memory`, `rabbit` or `unreachable` (the default is off); CI runs all three extra modes in parallel with the default job. The
`ticketing-ops` tool is in the image under `/app/ops/`; the live updates contract frontends use is [docs/live-updates.md](docs/live-updates.md).

`Tenancy:DefaultTenantId` was removed in feature 002: the organizer now comes from the credential's
`tenant_id` claim, and a leftover value is ignored. Organizers live in the `organizers` table; add,
rename, suspend and reactivate them with the SQL in [docs/operations/organizers.md](docs/operations/organizers.md).
Rate-limit and CORS changes apply on restart. Avoid `Cors:AllowedOrigins: ["*"]`: list the websites
instead (the frontends call the API through their own server, so the default empty list is usually right).

A deployed environment needs at least:

```text
Authentication__Schemes__Bearer__Authority=https://login.example.com/realms/acme
Authentication__Schemes__Bearer__ValidAudiences__0=acme-ticketing-api
Identity__Claims__Roles=roles                     # if the provider names the role claim differently
Cors__AllowedOrigins__0=https://portal.acme.example   # only if a browser calls the API directly
```

Docker Compose reads `POSTGRES_USER`, `POSTGRES_PASSWORD`, `POSTGRES_DB`, `POSTGRES_PORT`, `REDIS_PASSWORD` and `REDIS_PORT` from
`.env`, and with the `messaging` profile `RABBITMQ_USER`, `RABBITMQ_PASSWORD`, `RABBITMQ_PORT`, `RABBITMQ_MANAGEMENT_PORT`, `MAILPIT_SMTP_PORT` and `MAILPIT_UI_PORT`. No secret is stored in source, `appsettings*.json` or the Dockerfile. The six secret settings, where a
deployed environment gets them and how to rotate them are in [docs/operations/secrets.md](docs/operations/secrets.md).

## Project structure

```text
backend/
  Acme.Ticketing.slnx, global.json, Directory.Build.props, Directory.Packages.props, .config/, Dockerfile
  src/
    Acme.Ticketing.Domain/          entities and their rules (events, venues, orders, check-ins, audit); no framework or database references
    Acme.Ticketing.Application/     use cases (EventService, VenueService, TicketTypeService, OrderService, OrderSettlement, CheckInService), jobs, commands, responses, abstractions
    Acme.Ticketing.Infrastructure/  EF Core + PostgreSQL, migrations, row locks, tenancy, interceptors, time zones, seeding, payment gateways, idempotency store, job hosting and lease store, read cache (Redis and memory), outbox, RabbitMQ and memory transport, notification senders, live figures
    Acme.Ticketing.Api/             controllers, request DTOs + validators, middleware, security, observability, the live updates hub, notification templates
    Acme.Ticketing.Operations/      ticketing-ops, the operator console tool for dead events (references Application and Infrastructure only; nothing references it)
  tests/
    Acme.Ticketing.UnitTests/         domain rules and services (NSubstitute, FakeTimeProvider)
    Acme.Ticketing.IntegrationTests/  the API against PostgreSQL in Docker (Testcontainers, Respawn)
    Acme.Ticketing.ArchitectureTests/ layer dependency rules and the Program.cs composition root
web/                                frontend apps (from feature 008)
docs/                               architecture, integrations, live-updates, ADRs, compliance report, operations/ (jobs, messaging, notifications, organizers, secrets)
.github/                            CI workflow (ci.yml) and dependabot.yml
.githooks/                          commit-msg hook
specs/                              Spec Kit feature specs, plans and tasks
docker-compose.yml, .env.example    local dependencies shared by backend and frontend
```

### Dependency direction

```text
Api ──► Application ──► Domain
 │            ▲
 └──► Infrastructure ──┘   (Infrastructure → Application, Domain)
```

- Domain references nothing else. Application references only Domain.
- Infrastructure implements Application's interfaces (repositories, unit of work, tenant, current user).
- Api references Infrastructure **only** from `Program.cs`, to call `AddInfrastructure`.
- The RabbitMQ, MailKit and AWS packages stay in Infrastructure, SignalR in Api (the one Redis exception is `LiveSetup`), and `Acme.Ticketing.Operations` depends on Application and Infrastructure only and no `src` project depends on it.
- Venue time zones are checked against the IANA database embedded in the NodaTime package, used only by
  Infrastructure (`ITimeZoneCatalog`), because the chiseled container image has no OS time zone data.
  Updating NodaTime updates the time zone data ([ADR 0016](docs/adr/0016-reference-data-and-money.md)).
- Each layer has one composition root (`AddApplication`, `AddInfrastructure`, `AddApi`/`UseApi`), and
  `Program.cs` only calls those. The architecture tests enforce all of this.

### Naming conventions

- Projects and namespaces: `Acme.Ticketing.<Layer>[.<Folder>]`, matching the folder path.
- Types, methods and properties: PascalCase. Interfaces: `I` prefix. Private fields: `_camelCase`.
- HTTP contract types: `<Action><Resource>Request` (Api), `<Action><Resource>Command` /
  `List<Resource>Query` / `<Resource>Response` (Application).
- URLs: `/api/v{version}/<plural-kebab-case-resource>`; JSON properties are camelCase.
- Tables and columns: snake_case (`events.starts_at`); constraints and indexes `pk_`, `ck_`, `ix_`.
- Tests: `<Behaviour>_<condition>_<result>` method names, one test class per behaviour area.

## Commit messages

`<type>: <summary>` with `- ` detail lines; see [CLAUDE.md](CLAUDE.md). The hook in
[.githooks/commit-msg](.githooks/commit-msg) enforces it once `core.hooksPath` is set.
