# Data Model: Read Cache for Venues, Ticket Types and Events

**Feature**: 011-redis-cache | Rules: spec FR-1101 to FR-1121 | Decisions: research R98–R106

The only persistent change is one table. Everything else is vocabulary of the cache and the shape of what it
keeps. No domain entity, response record, endpoint or existing table changes.

## Database: `cache_epoch` (R101)

One row that makes every kept answer unusable when raised. It is Infrastructure bookkeeping, like `JobLease`;
it is not a domain entity.

| Column | Type | Rules |
|---|---|---|
| `id` | smallint | Primary key, `CHECK (id = 1)`: there is exactly one row |
| `epoch` | bigint | NOT NULL, starts at 0, only ever raised |

- Created by the additive migration `AddCacheEpoch`, which also inserts the row `(1, 0)`. The migration is
  not applied automatically in Production (`DAT-03`).
- No `tenant_id`, no stamps, no version column, no soft delete, no audit row, and no global query filter: the
  row holds no tenant data. Mapping: `CacheEpochConfiguration` in Infrastructure, with a plain class
  `CacheEpochRow` that Domain and Application never see.
- Raised by `UPDATE cache_epoch SET epoch = epoch + 1` (EF `ExecuteUpdateAsync`, provider-neutral, so no
  interceptor runs), then read back. Readers compare for inequality only, so concurrent raises are harmless.
- Read at most every `Cache:EpochCheckSeconds` per copy, and before the first cache use after a failure.
- The integration test reset ignores this table (R110).

## Cache vocabulary (Application, `Application/Caching`)

| Type | Fields | Rules |
|---|---|---|
| `CacheKind` | `Venue`, `TicketType`, `Event` | Metric tag `kind`: `venue`, `ticket-type`, `event` |
| `CacheScope` | `TenantId`, `Module`, `Name` | Names: `venues`, `events`, `ticket-types:{eventId}`. The scope key is `{tenantId}:{module}:scope:{name}:e{epoch}`; the adapter adds the epoch |
| `CacheEntryKey` | `Scope`, `Kind`, `Entity`, `Id` or `QueryHash` | The entry key is `{tenantId}:{module}:{entity}:{id}` or `{tenantId}:{module}:{entity}:list:{queryHash}`. The tenant ID is the first segment, in braces |
| `CacheLookup` | `Status`, `Token`, `Payload`, `Reason` | `Status` is `Hit`, `Miss` or `Unavailable`. `Token` is always set (the scope's current token, or a fresh one when the scope has none). `Reason` only with `Unavailable` |
| `FallbackReason` | `Timeout`, `CircuitOpen`, `Error`, `EpochPending`, `Unreadable`, `ShapeMismatch` | The `reason` tag of `cache.fallbacks` |
| `CacheOptions` | see [contracts/settings.md](contracts/settings.md) | Application options, validated at start |

**Query hash**: SHA-256 (base64url, 43 characters) of the canonical form: `name=value` pairs of every public
property of the list query record, sorted by name, joined with `|`, `null` written as an empty value, dates as
`O` in UTC, numbers and booleans with the invariant culture. Properties are discovered by reflection, so a
new filter joins the form without a code change.

## What is stored

The stored value is `{token}|{shapeVersion}|{json}`. `token` and `shapeVersion` contain no `|`. Nothing else
is stored per entry; the expiry is the cache's own (`EX ttl`, FR-1104).

| Read | Stored `json` | Notes |
|---|---|---|
| One venue | `VenueResponse` | As the API returns it, including `version` |
| Venue list page | `PagedResult<VenueResponse>` | `Extra` is null for venues |
| One event | `EventResponse` | Includes the nested `EventVenueResponse` (id and name) |
| Event list page | `PagedResult<EventResponse>` | `Extra` is null for events |
| One ticket type | `CachedTicketType` | The response **without** sold, held and available (R102) |
| Ticket type list page | `CachedTicketTypePage` | Items, page, page size, total count and `TicketsOffered` |

No `TenantId` and no deletion field is in any payload (they are not in the response records either,
`API-08`). The tenant exists only in the key.

### `CachedTicketType` (internal to Application)

Every property of `TicketTypeResponse` except `TicketsSold`, `TicketsHeld` and `TicketsAvailable`:
`Id`, `EventId`, `Name`, `Description`, `Price`, `Currency`, `Quantity`, `SalesStartsAt`, `SalesEndsAt`,
`Version`, `CreatedAt`, `CreatedBy`, `UpdatedAt`, `UpdatedBy`. A Mapperly mapper builds it from a response
(dropping the three figures) and builds a response from it plus a `TicketCounts` (the same
`SoldOf`, `HeldOf`, `AvailableOf(id, quantity)` the service already uses). A unit test fails when
`TicketTypeResponse` gains a property that `CachedTicketType` neither carries nor declares as live.

### `CachedTicketTypePage`

`IReadOnlyList<CachedTicketType> Items`, `int Page`, `int PageSize`, `int TotalCount`, `long TicketsOffered`.
The decorator rebuilds `PagedResult<TicketTypeResponse>` with `Extra = { ticketsOffered }`, as the service does
(`TicketTypeService.TicketsOfferedMetaKey`). `Extra` is not serialized itself (an `object` value would come
back as a JSON element).

## State of an answer

```text
(none) ──read, token T──▶ loading ──store if scope token is still T──▶ kept (token T, ttl)
                              │                                            │
                              └─ store refused (a write replaced T) ─▶ dropped
kept ──ttl passes────────────────────────────────────────────────────────▶ gone
kept ──write replaces the scope token / epoch raised / shape differs──────▶ unusable (ignored, replaced, expires)
```

## Invalidation table

Defined once in `CacheInvalidator.ScopesFor`, shown in [research.md R99](research.md#r99-invalidation-by-replacing-scope-tokens-fr-1106-fr-1112)
and [contracts/cache-port.md](contracts/cache-port.md).

## Configuration

See [contracts/settings.md](contracts/settings.md): `Cache:Enabled`, `Provider`, `TtlSeconds`,
`OperationTimeoutMilliseconds`, `EpochCheckSeconds`, `Breaker:*` and the secret `Redis:ConnectionString`.

## Seed data

`DevDataSeeder` changes no data it did not already create. After it saves, it replaces the three scope kinds
of the seeded tenant (R108). Nothing else is seeded.
