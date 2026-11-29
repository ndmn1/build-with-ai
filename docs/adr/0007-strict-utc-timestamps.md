# 0007. Strict UTC timestamps

- Status: Accepted
- Date: 2026-11-29
- Feature: 001-foundation-events-crud
- Related: R5, R17; clarification Q2

## Context

Events have start and end times, and the list endpoint filters on `startsFrom` / `startsTo`.
Organizers and attendees are in different time zones.

By default, `System.Text.Json` and MVC model binding read a timestamp without an offset (for example
`2027-03-01T19:00:00`) as the server's *local* time. That silently accepts ambiguous input and can
shift an event by hours depending on where the server runs. Clarification Q2 decided that the API
does not keep the client's original offset.

PostgreSQL `timestamptz` stores microseconds, while .NET `DateTimeOffset` has 100 ns ticks, so a value
could read back different from the value returned at creation.

## Decision

- All timestamps are `DateTimeOffset`.
- Input must be ISO 8601 with `Z` or an explicit offset (`+07:00`). A value without an offset is
  rejected with a 400 naming the field.
  - JSON bodies: `StrictUtcDateTimeOffsetConverter`, registered globally in `AddJsonOptions`.
  - Query strings and other non-body sources: `StrictDateTimeOffsetModelBinder`, inserted first in the
    model binder providers. Both use the same `StrictTimestamp.TryParse` rules.
- Output is always UTC with `Z` (`StrictTimestamp.Format`).
- Inside the domain, every timestamp is converted to UTC (`+00:00`) and truncated to whole
  microseconds by `Entity.UtcMicroseconds` before it is stored or compared. The list filter bounds go
  through the same function.
- "Now" comes from `TimeProvider` (the system clock in production, `FakeTimeProvider` in unit tests).

## Alternatives considered

- Accepting offset-less values as UTC: silently wrong for clients in other zones.
- Keeping the original offset: rejected in clarification Q2.

## Consequences

Positive:

- No ambiguous timestamps enter the system; the meaning of a value does not depend on server
  settings.
- A value read back always equals the value returned at creation.
- Any new `DateTimeOffset` property in a request or query string gets the same rules automatically.

Negative / trade-offs:

- Clients must always send an offset. Some client libraries serialise local times without one by
  default.
- In a query string, a `+` offset must be URL-encoded as `%2B`. An unencoded `+` is decoded as a space,
  the value no longer parses, and the request gets a 400. `Z` needs no encoding.
- A client that sends `+07:00` gets the value back with `Z`. Clients must compare instants, not
  strings.
- Precision below one microsecond is dropped without an error.
- The rules cover `DateTimeOffset` only. Do not use `DateTime` in request or response models; it would
  not go through the converter or binder.

For later features: the frontend apps (008–010) and the generated API client must send `Z` or an
offset and URL-encode query values.

## Implementation

- [StrictUtcDateTimeOffsetConverter.cs](../../backend/src/Acme.Ticketing.Api/Infrastructure/StrictUtcDateTimeOffsetConverter.cs) (`StrictTimestamp` and the JSON converter)
- [StrictDateTimeOffsetModelBinder.cs](../../backend/src/Acme.Ticketing.Api/Infrastructure/StrictDateTimeOffsetModelBinder.cs)
- [ModelBindingProblemFactory.cs](../../backend/src/Acme.Ticketing.Api/Infrastructure/ModelBindingProblemFactory.cs) (400 naming the field)
- [Api DependencyInjection.cs](../../backend/src/Acme.Ticketing.Api/DependencyInjection.cs) (converter and binder registration)
- [Entity.cs](../../backend/src/Acme.Ticketing.Domain/Common/Entity.cs) (`UtcMicroseconds`)
- [Event.cs](../../backend/src/Acme.Ticketing.Domain/Events/Event.cs)
- [EventRepository.cs](../../backend/src/Acme.Ticketing.Infrastructure/Persistence/Repositories/EventRepository.cs) (filter bounds)
- [EntityTests.cs](../../backend/tests/Acme.Ticketing.UnitTests/Domain/Common/EntityTests.cs)
- [CreateEventTests.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/Events/CreateEventTests.cs) (offset-less value → 400)
- [ListEventsTests.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/Events/ListEventsTests.cs) (encoded offset in the start range)
