# Quickstart: Read Cache for Venues, Ticket Types and Events

**Feature**: 011-redis-cache | Proves: SC-1101 to SC-1109, spec User Stories 1–4

A validation guide, not an implementation. Commands run from the repository root unless noted. Setup of the
user secret and the token is the same as in the README's "Getting started" (a token from `dotnet user-jwts`).
Contracts: [cache-port.md](contracts/cache-port.md), [settings.md](contracts/settings.md),
[telemetry.md](contracts/telemetry.md).

## Prerequisites

Docker running, `.env` copied from `.env.example` (it now includes the Redis password and the `Cache__*`
keys), and `dotnet user-secrets` set for the database as before. Add the Redis connection string as a secret:

```bash
dotnet user-secrets set "Cache:Redis:ConnectionString" "localhost:6379,password=<REDIS_PASSWORD from .env>" --project backend/src/Acme.Ticketing.Api
docker compose --profile tracing up -d      # PostgreSQL, Redis, and the Aspire dashboard for metrics
cd backend && dotnet run --project src/Acme.Ticketing.Api
```

## 1. Cache off by default (FR-1114)

Start the service with no `Cache__*` variables set. It starts, reads work, and the dashboard shows no
`cache.*` counters. `docker compose exec redis redis-cli -a <password> dbsize` stays 0.

## 2. See a hit (User Story 1, SC-1108)

Set `Cache__Enabled=true` (it is in `.env.example`) and restart. With a token for an organizer:

```bash
curl -s -H "Authorization: Bearer $TOKEN" http://localhost:5000/api/v1/events/<eventId>   # miss
curl -s -H "Authorization: Bearer $TOKEN" http://localhost:5000/api/v1/events/<eventId>   # hit, same body
```

Expect the same JSON both times. In the Aspire dashboard (http://localhost:18888, metrics,
`Acme.Ticketing.Cache`) `cache.misses{kind=event}` is 1 and `cache.hits{kind=event}` is 1. The Redis keys start
with the organizer ID in braces (`redis-cli --scan`), never with a bare item ID.

## 3. Update shows at once (User Story 2, SC-1102)

Change the event's title with `PUT` and its current `version`, then `GET` it again: the new title and the new
version, and `cache.invalidations{kind=event,outcome=done}` rose by 1. Repeat for a venue (rename it, then read
an event that uses it: the new venue name) and a ticket type (change the price, read the item and the list).
Delete a ticket type and read the list: it is gone and `ticketsOffered` is lower.

## 4. Live figures are never old (SC-1107)

Read a ticket type, place and pay an order for it, read the ticket type again: `ticketsSold` is higher and
`ticketsAvailable` lower, while the second read is a hit (`cache.hits{kind=ticket-type}` rose).

## 5. Organizers are apart (SC-1103)

With a token of organizer B, `GET /api/v1/events/<A's eventId>` is 404, exactly as with the cache off. A
list read with the same filter and page by two organizers returns each its own data.

## 6. Lose the cache (User Story 3, SC-1104, SC-1105)

```bash
docker compose stop redis
```

Every read and write still answers with its usual status code. The log shows a warning (once per 30 seconds)
and the dashboard `cache.fallbacks{reason=…}` rises; `/health/ready` is `Degraded` but 200 once the breaker is
open. While Redis is stopped, update the event. Then:

```bash
docker compose start redis
```

Wait one `Cache:EpochCheckSeconds` (2) and read the event: the new title, never the one cached before the
outage, with no restart and no manual flush. Check `cache.invalidations{outcome=epoch}` rose when the write
was made.

## 7. Switch off, bad settings (User Story 4)

- Set `Cache__Enabled=false` and restart: as step 1.
- Set `Cache__TtlSeconds=0` with the cache on: the service stops at start, naming `Cache:TtlSeconds`.
- Set `Cache__Provider=Redis` and remove the connection string: it stops naming
  `Cache:Redis:ConnectionString`, without printing any value.

## Automated checks

```bash
cd backend
dotnet test -c Release --filter "Category!=Performance"                       # unit, architecture, integration with the cache off
ACME_TEST_CACHE=redis dotnet test tests/Acme.Ticketing.IntegrationTests -c Release --filter "Category!=Performance"
ACME_TEST_CACHE=unreachable dotnet test tests/Acme.Ticketing.IntegrationTests -c Release --filter "Category!=Performance"
dotnet test tests/Acme.Ticketing.IntegrationTests -c Release --filter "FullyQualifiedName~Caching"            # the new tests
dotnet test tests/Acme.Ticketing.IntegrationTests -c Release --filter "Category=Performance&FullyQualifiedName~CachePerformance"   # SC-1101, local only
```

Expected: all three modes pass with the same results; the coverage gate stays at or above 80 % on Domain and
Application (SC-1109); `docs/compliance-report.md` lists `INT-04` as Pass with its files and tests, and its
verify step ("update invalidates the cached value") is `CacheInvalidationTests`.
