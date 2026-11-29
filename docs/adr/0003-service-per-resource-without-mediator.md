# 0003. One application service per resource, no mediator

- Status: Accepted
- Date: 2026-11-29
- Feature: 001-foundation-events-crud
- Related: R3, R4, R10, R16; A03, API-04, API-07, API-08, TST-01; constitution v1.1.0 principle I

## Context

The Application layer needs a shape for use cases that later features copy. Requirements:

- the flow request DTO → command → entity → response DTO is explicit, and entities never leave the
  API (`A03`, `API-08`);
- use cases are easy to unit test with NSubstitute (`TST-01`);
- invariants are enforced by the domain, not by a mapper (constitution v1.1.0 principle I).

A common .NET pattern is a mediator (MediatR) with one handler per request and pipeline behaviours for
cross-cutting concerns. MediatR has been commercially licensed since v13.

## Decision

- One application service per resource: `IEventService` / `EventService`, registered in
  `AddApplication`.
- Service methods take command and query records (`CreateEventCommand`, `UpdateEventCommand`,
  `ListEventsQuery`) and return response models (`EventResponse`, `PagedResult<EventResponse>`).
- No mediator library and no hand-rolled `ICommandHandler<T>` dispatcher.
- Mapping uses Riok.Mapperly (R16):
  - `EventsApiMapper` (Api) maps request DTOs to commands and queries;
  - `EventMapper` (Application) maps `Event` to `EventResponse` and ignores tenant and deletion fields;
  - command → entity goes through `Event.Create(...)` and `event.Update(...)`, never a generated
    mapper, because those methods enforce the invariants and take the current time.
- Errors are exceptions, not result types (R10): the domain throws `DomainValidationException`, the
  service throws `NotFoundException` / `ConflictException`, and `GlobalExceptionHandler` maps them to
  ProblemDetails.
- What a mediator pipeline would do is covered elsewhere: validation by `ValidationActionFilter`
  ([0002](0002-controllers-over-minimal-apis.md)), error mapping and logging by the central handler.

## Alternatives considered

- MediatR: commercial licence since v13, and more types per use case with no requirement that needs
  pipeline behaviours yet.
- A hand-rolled `ICommandHandler<T>` dispatcher: same extra types, no current benefit.
- Mapperly constructor mapping into the entity (R16): skips the invariant checks or duplicates them.
- Result-pattern returns instead of exceptions (R10): would add a second error path next to the
  central exception mapper that the checklist and constitution describe.

## Consequences

Positive:

- Few types per resource; a reader can follow a request from controller to service to repository.
- Unit tests substitute `IEventRepository`, `IUnitOfWork` and use `FakeTimeProvider`.
- No licence dependency.

Negative / trade-offs:

- There is no pipeline to hook cross-cutting behaviour into. A new concern must use an existing seam
  (MVC filters, the exception handler, `IUnitOfWork`, EF Core interceptors) or this decision must be
  revisited.
- A service interface can grow large as a resource gains use cases. Split by resource, not by layer
  convenience, if that happens.

For later features:

- New resources (venues and ticket types in 003, orders in 004) add their own `I<Resource>Service`,
  command/query records, an `Application` mapper for responses and an Api mapper for requests.
- Commands become entities only through domain factory and behaviour methods.

## Implementation

- [EventService.cs](../../backend/src/Acme.Ticketing.Application/Events/EventService.cs) (`IEventService` and `EventService`)
- [EventModels.cs](../../backend/src/Acme.Ticketing.Application/Events/EventModels.cs)
- [ListEventsQuery.cs](../../backend/src/Acme.Ticketing.Application/Events/ListEventsQuery.cs)
- [EventMapper.cs](../../backend/src/Acme.Ticketing.Application/Events/EventMapper.cs)
- [EventsApiMapper.cs](../../backend/src/Acme.Ticketing.Api/Mapping/EventsApiMapper.cs)
- [Event.cs](../../backend/src/Acme.Ticketing.Domain/Events/Event.cs)
- [DomainValidationException.cs](../../backend/src/Acme.Ticketing.Domain/Common/DomainValidationException.cs)
- [NotFoundException.cs](../../backend/src/Acme.Ticketing.Application/Common/NotFoundException.cs)
- [ConflictException.cs](../../backend/src/Acme.Ticketing.Application/Common/ConflictException.cs)
- [GlobalExceptionHandler.cs](../../backend/src/Acme.Ticketing.Api/Infrastructure/GlobalExceptionHandler.cs)
- [Application DependencyInjection.cs](../../backend/src/Acme.Ticketing.Application/DependencyInjection.cs)
- [EventServiceTestBase.cs](../../backend/tests/Acme.Ticketing.UnitTests/Application/Events/EventServiceTestBase.cs)
