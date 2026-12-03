# Quickstart: validating Venues and Ticket Types

**Feature**: 003-venues-ticket-types

This guide shows that the feature works end to end once it is implemented. The rules are in
[contracts/](contracts/) and the entities in [data-model.md](data-model.md). Commands run from
`backend/`. It assumes the setup from [002 quickstart](../002-tenancy-auth-audit/quickstart.md)
section 1: the service runs in Development, and the shell variables `$ADMIN`, `$MANAGER`, `$DOOR`
and `$OTHER` hold tokens.

```bash
API=http://localhost:5080/api/v1
call() { curl -s -H "Authorization: Bearer $1" -H "Content-Type: application/json" "${@:2}"; }
```

## 1. Seed data (FR-226)

`call $ADMIN $API/venues` → 200 with `Blue Note Club`, `City Park Grounds`, `Riverside Hall`
(sorted by name). `call $ADMIN $API/events` → every sample event has a `venue`, and
`call $ADMIN $API/events/0193f1d2-5eed-7000-8000-000000000001/ticket-types` lists its ticket types
cheapest first, with `meta.ticketsOffered`. Restart the service: the counts don't change.

## 2. A sellable event in 4 requests (SC-207)

```bash
V=$(call $MANAGER -X POST $API/venues -d '{"name":"Quickstart Hall","addressLine1":"Main St 1","city":"Berlin","country":"de","timeZone":"europe/berlin","capacity":500}' | jq -r .data.id)
E=$(call $MANAGER -X POST $API/events -d "{\"title\":\"Quickstart Gig\",\"startsAt\":\"2027-06-01T18:00:00Z\",\"endsAt\":\"2027-06-01T22:00:00Z\",\"venueId\":\"$V\"}" | jq -r .data.id)
call $MANAGER -X POST $API/events/$E/ticket-types -d '{"name":"General admission","price":25,"currency":"EUR","quantity":400}'
call $MANAGER -X POST $API/events/$E/ticket-types -d '{"name":"VIP","price":80,"currency":"EUR","quantity":50}'
```

Expected: 201 each. The venue shows `"country": "DE"` and `"timeZone": "Europe/Berlin"`. The event
shows `"venue": {"id": "$V", "name": "Quickstart Hall"}`, and the prices are `25.00` and `80.00`.
`GET $API/events/$E/ticket-types` → `meta.ticketsOffered` = 450. The event's `version` is still 1.

## 3. Venue rules (US1)

| Request (as `$MANAGER`) | Expected |
|---|---|
| `POST /venues` with name ` quickstart hall ` | 409 "A venue with this name already exists." |
| `POST /venues` with `country: "XX"`, `timeZone: "Mars/Base"`, `capacity: 0`, empty `name` | 400 with four `errors` keys |
| `PUT /venues/$V` with an old `version` | 409 |
| `PUT /venues/$V` with `capacity: 300` | 400 `errors.capacity` "1 event(s) at this venue offer more tickets than the new capacity." |
| `DELETE /venues/$V` | 409 "The venue is used by 1 current event(s) and can't be deleted." |
| `GET /venues?country=de&sort=-createdAt` | 200, newest first |
| `GET /venues?sort=capacity` and `GET /venues?foo=1` | 400 naming the parameter |

## 4. Capacity and ticket type rules (US2, US3)

| Request | Expected |
|---|---|
| `POST /events/$E/ticket-types` `quantity: 100` | 400 `errors.quantity` "The venue holds 500 tickets and this event already offers 450; this change would offer 550." |
| same with `currency: "USD"`, `quantity: 10` | 400 `errors.currency` "All ticket types of this event use EUR." |
| same with `price: 10.005` | 400 `errors.price` |
| same with `name: "vip"` | 409 |
| same with `salesEndsAt` after the event's end | 400 `errors.salesEndsAt` |
| `PUT /events/$E` with the event body, its current `version` and `venueId` of the seeded `Blue Note Club` | 400 `errors.venueId` "The event offers 450 tickets but the venue holds 150." |
| `PUT /events/$E` with `venueId` of an `$OTHER` venue, then with a random GUID | 400 `errors.venueId` "Venue not found." both times |
| `PUT /events/$E` without `venueId` | 200, `venue: null`; adding a ticket type of 10 000 now succeeds (no capacity), delete it again |
| `GET /events?venueId=$V` | only events at that venue |
| `GET /events/$E/ticket-types/<id of a ticket type of another event>` | 404 |
| `DELETE /events/$E/ticket-types/<VIP id>` | 204; `meta.ticketsOffered` drops by 50 |
| An event whose `endsAt` has passed (insert one in `psql` or move the clock in tests): `POST` / `PUT` / `DELETE` a ticket type | 400 `errors.eventId` "The event has ended…"; `GET` still 200 |

## 5. Roles and isolation (US4, SC-201, SC-202)

- `$DOOR`: `GET` venues and ticket types → 200; every `POST`, `PUT`, `DELETE` → 403 (even for
  IDs that don't exist).
- `$OTHER`: every venue and ticket type operation on IDs from section 2 → 404. Its venue list's
  `meta.totalCount` doesn't include them.
- No token → 401 on every new route.
- `dotnet test tests/Acme.Ticketing.IntegrationTests -c Release --filter "FullyQualifiedName~AuthorizationMatrixTests"`
  covers 401/403/404 for every operation.

## 6. Audit trail (US4)

1. As `$MANAGER`: `PUT` the `General admission` ticket type with `price: 30`.
2. As `$ADMIN`: `GET $API/audit-records?itemType=ticket-type&itemId=<id>` → `ticket-type.updated`
   with `{"field":"price","oldValue":"25.00","newValue":"30.00"}`, then `ticket-type.created`.
3. `GET $API/audit-records?itemType=event&itemId=$E` after the venue change in section 4 →
   `event.updated` with a `venueId` change. The ticket type changes added no event record.
4. Refused requests from sections 3–4 added no records. Delete a venue and query it by
   `itemType=venue&itemId=` → all its records, including `venue.deleted`.

## 7. Concurrency (SC-203)

```bash
dotnet test tests/Acme.Ticketing.IntegrationTests -c Release --filter "FullyQualifiedName~CapacityConcurrencyTests"
```

Expected: 50 repetitions per scenario, 0 events above capacity, and every refusal is the 400
capacity error (never 409 or 500).

## 8. Migration keeps existing events (SC-205)

On a database at `AddOrganizersAndAuditTrail` with events, run `dotnet ef database update`. Every
event keeps all its values and has `venue: null`. `MigrationTests` automates this.

## 9. Automated checks

```bash
dotnet format --verify-no-changes
dotnet build -c Release                                   # 0 warnings
dotnet test -c Release --filter "Category!=Performance"
dotnet test tests/Acme.Ticketing.IntegrationTests -c Release --filter "Category=Performance"   # SC-206 (and SC-107, SC-110), local
dotnet ef migrations has-pending-model-changes --project src/Acme.Ticketing.Infrastructure --startup-project src/Acme.Ticketing.Api
```

Expected: all pass, Domain + Application line coverage ≥ 80 %, and SC-206 p95 < 1 s for venue
list and get and ticket type list and get with 1 000 venues and 10 000 ticket types.

## 10. Container check (research R42)

Build and run the image (`docker build -f backend/Dockerfile …` from the repository root). Then
`POST /venues` with `timeZone: "Europe/Berlin"` → 201, which shows that time zone validation does
not depend on OS time zone data.
