# 0016. Reference data in code, embedded time zones, and exact prices at the currency's scale

- Status: Accepted
- Date: 2026-12-02
- Feature: 003-venues-ticket-types
- Related: R41, R42, R43, R48; A01, DAT-02, DAT-05, SEC-07; FR-201, FR-203, FR-212, FR-214, FR-215

## Context

Venues need a valid country and IANA time zone, and ticket types a price in a valid currency (FR-201,
FR-212). The Api runs with invariant globalization, so `RegionInfo` and culture currency data can't be
relied on. The runtime image is `aspnet:10.0-noble-chiseled` (ADR 0010), which has no `tzdata`: a
`TimeZoneInfo` lookup would pass on developer machines and in CI and fail in the container. Prices
must be exact, and the audit trail compares stored and new values as text (ADR 0013), so `25.000`
against `25.00` would show up as a change. Names must be unique ignoring case (FR-203, FR-214), also
under races.

## Decision

- **Countries**: `CountryCodes` in Domain, the 249 assigned ISO 3166-1 alpha-2 codes. Input is trimmed
  and upper-cased (`de` → `DE`).
- **Currencies**: `CurrencyCodes` in Domain, active ISO 4217 codes with their minor units (`EUR` 2,
  `JPY` 0, `KWD` 3, `CLF`/`UYW` 4). Funds, precious metals, `XDR`, bond-market units and the test and
  "no currency" codes `XTS`/`XXX` are left out. Input is trimmed and upper-cased.
- **Time zones**: `ITimeZoneCatalog` in Application, implemented in Infrastructure over NodaTime's
  embedded IANA database (`DateTimeZoneProviders.Tzdb`). The match ignores case and returns the
  database's spelling (`europe/berlin` → `Europe/Berlin`). The service resolves the canonical ID before
  calling the domain, and the request validator uses the same catalog. NodaTime is referenced by
  Infrastructure only (architecture test).
- **Money**: the price is a `decimal` and a JSON number, with the currency beside it. A price may have
  no more significant decimals than the currency allows (`10.500` EUR is accepted, `10.005` EUR and
  `10.5` JPY are refused with `errors.price`), and the domain normalizes the scale to the currency's
  minor units (`25` → `25.00` EUR). Storage is unconstrained PostgreSQL `numeric`, so the scale survives
  a round trip; `ck_ticket_types_price_range` allows `0`–`1 000 000` and `scale(price) <= 4`.
- **Case-insensitive unique names**: a stored generated column `normalized_name = lower(name)` per table,
  mapped as an EF Core shadow property (not in Domain, not audited), with a unique index
  (`ux_venues_tenant_id_normalized_name`, `ux_ticket_types_event_id_normalized_name`). The service or the
  aggregate checks first for a clear message; the unit of work maps a violation of either index, by
  constraint name, to the same 409 detail.

## Alternatives considered

- `TimeZoneInfo` with the `-extra` chiseled image: a larger image, and the data comes from the OS.
- A hand-copied list of IANA names: goes stale with nothing to update it.
- `RegionInfo` / `CultureInfo` for countries and minor units: disabled by invariant globalization, and
  culture data doesn't follow ISO 4217.
- Integer minor units (`2500`) in the API and storage: clients must know each currency's exponent, and
  audit records would show `2500 → 3000`.
- `numeric(10,3)`: EF Core reads `25.000`, so the scale would have to be fixed on every read.
- An expression index on `lower(name)`, `citext` or a nondeterministic collation: not modelled by EF
  Core, or an extension/collation dependency that changes `LIKE` and sorting.

## Consequences

Positive:

- Validation behaves the same in every environment, including the container.
- A price reads the same in the API, the database and audit records (`"25.00"` → `"30.00"`), and an
  unchanged price is never reported as a change.
- Uniqueness holds under races, with the same 409 body for the check and the race.

Negative / trade-offs:

- The country and currency tables are code: an ISO change needs a release. The NodaTime package
  version is the time zone data version, so it must be kept current.
- Lower-casing in .NET (the check) and in PostgreSQL (the index) can differ for a few non-ASCII
  letters; the index is the final word, with the same 409.

## Implementation

- [CountryCodes.cs](../../backend/src/Acme.Ticketing.Domain/Reference/CountryCodes.cs), [CurrencyCodes.cs](../../backend/src/Acme.Ticketing.Domain/Reference/CurrencyCodes.cs)
- [ITimeZoneCatalog.cs](../../backend/src/Acme.Ticketing.Application/Abstractions/ITimeZoneCatalog.cs), [NodaTimeZoneCatalog.cs](../../backend/src/Acme.Ticketing.Infrastructure/TimeZones/NodaTimeZoneCatalog.cs)
- [TicketType.cs](../../backend/src/Acme.Ticketing.Domain/TicketTypes/TicketType.cs) (price rules and scale), [Venue.cs](../../backend/src/Acme.Ticketing.Domain/Venues/Venue.cs)
- [VenueConfiguration.cs](../../backend/src/Acme.Ticketing.Infrastructure/Persistence/Configurations/VenueConfiguration.cs), [TicketTypeConfiguration.cs](../../backend/src/Acme.Ticketing.Infrastructure/Persistence/Configurations/TicketTypeConfiguration.cs), [UnitOfWork.cs](../../backend/src/Acme.Ticketing.Infrastructure/Persistence/Repositories/UnitOfWork.cs)
- [CountryCodesTests.cs](../../backend/tests/Acme.Ticketing.UnitTests/Domain/Reference/CountryCodesTests.cs), [CurrencyCodesTests.cs](../../backend/tests/Acme.Ticketing.UnitTests/Domain/Reference/CurrencyCodesTests.cs), [TimeZoneCatalogTests.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/Reference/TimeZoneCatalogTests.cs), [LayerDependencyTests.cs](../../backend/tests/Acme.Ticketing.ArchitectureTests/LayerDependencyTests.cs)
