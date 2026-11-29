# 0004. Optimistic concurrency with a version in the request body

- Status: Accepted
- Date: 2026-11-29
- Feature: 001-foundation-events-crud
- Related: R7; D01, D07, DAT-02, DAT-04; clarifications Q1 and Q3

## Context

Two people working for the same organizer can edit the same event at the same time. `D07` chooses optimistic concurrency,
and `DAT-04` requires a stale update to return 409. The spec adds:

- a stale or resent update always gets 409 (clarification Q1);
- `DELETE` takes no version (clarification Q3);
- a missing version is a 400 field error (spec edge case).

The mechanism must work on any database provider: `D01` / `DAT-02` keep provider-specific code inside
Infrastructure, so PostgreSQL `xmin` or SQL Server `rowversion` cannot leak into the model.

## Decision

- The base `Entity` has `long Version`. `TicketingDbContext` marks it as a concurrency token on every
  `Entity` type.
- `AuditVersionInterceptor` sets `Version = 1` on insert and increments it on every update, including
  the update that a soft delete becomes.
- Every event response includes `version` (an integer).
- `PUT /api/v1/events/{id}` takes `version` in the JSON body, required and positive.
  `UpdateEventRequest.Version` is `long?`, so a missing value is a 400 field error, not 0.
- `EventService.UpdateAsync`:
  1. loads the event (404 if missing, deleted or foreign);
  2. compares `command.Version` with the loaded version; a mismatch throws `ConflictException` → 409;
  3. calls the domain `Update`;
  4. sets the caller's version as the token's original value (`IRepository<T>.SetOriginalVersion`);
  5. saves.
- If another request saved in between, EF Core raises `DbUpdateConcurrencyException`. `UnitOfWork`
  turns it into `ConflictException`, so the loser of a race also gets 409 and nothing changes.
- `DELETE` takes no version.

## Alternatives considered

- `ETag` + `If-Match`: the standard result for a failed precondition is 412, but the constitution,
  `DAT-04` and the spec require 409; a missing header would be 428, not the 400 field error the spec
  asks for.
- A GUID token: works, but is harder to read in logs and tests.
- Provider row versions (`xmin`, `rowversion`): provider-specific, forbidden outside Infrastructure.

## Consequences

Positive:

- Works on any EF Core relational provider with no provider-specific column.
- Every entity derived from `Entity` gets the token and the increment with no extra code.
- The PUT body is self-contained; clients do not need to handle headers.
- The race is covered by an integration test: 50 iterations of two parallel updates with the same
  version, where exactly one gets 200 and the other 409.

Negative / trade-offs:

- Clients must read before they write and send back the version they last saw.
- A resent identical PUT gets 409, not the earlier 200 (by design, clarification Q1). A client that
  retries after a timeout must re-read the event to learn whether its update was saved.
- No HTTP conditional-request support (`ETag`, `If-Match`, `304`), so standard HTTP caches cannot use
  it.
- The increment lives in a `SaveChanges` interceptor. `ExecuteUpdate` / `ExecuteDelete` and raw SQL
  bypass interceptors, so they would not bump `Version` or set audit fields. Avoid them for entities,
  or update the version explicitly.

For later features:

- New mutable resources (venues, ticket types, orders) reuse the same pattern: `version` in every
  response, `version` required in the update body, `SetOriginalVersion` before saving.

## Implementation

- [Entity.cs](../../backend/src/Acme.Ticketing.Domain/Common/Entity.cs)
- [TicketingDbContext.cs](../../backend/src/Acme.Ticketing.Infrastructure/Persistence/TicketingDbContext.cs) (`IsConcurrencyToken`)
- [AuditVersionInterceptor.cs](../../backend/src/Acme.Ticketing.Infrastructure/Persistence/Interceptors/AuditVersionInterceptor.cs)
- [IRepository.cs](../../backend/src/Acme.Ticketing.Application/Abstractions/IRepository.cs) (`SetOriginalVersion`)
- [Repository.cs](../../backend/src/Acme.Ticketing.Infrastructure/Persistence/Repositories/Repository.cs)
- [UnitOfWork.cs](../../backend/src/Acme.Ticketing.Infrastructure/Persistence/Repositories/UnitOfWork.cs)
- [EventService.cs](../../backend/src/Acme.Ticketing.Application/Events/EventService.cs) (`UpdateAsync`)
- [UpdateEventRequest.cs](../../backend/src/Acme.Ticketing.Api/Contracts/Events/UpdateEventRequest.cs)
- [ConflictException.cs](../../backend/src/Acme.Ticketing.Application/Common/ConflictException.cs)
- [UpdateConcurrencyTests.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/Events/UpdateConcurrencyTests.cs)
- [UpdateEventTests.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/Events/UpdateEventTests.cs)
- [EventServiceUpdateTests.cs](../../backend/tests/Acme.Ticketing.UnitTests/Application/Events/EventServiceUpdateTests.cs)
