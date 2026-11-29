# 0002. Controllers over minimal APIs

- Status: Accepted
- Date: 2026-11-29
- Feature: 001-foundation-events-crud
- Related: R2, R4, R10; API-01, API-02, API-03, API-04, API-05, API-06

## Context

ASP.NET Core offers two ways to write HTTP endpoints: MVC controllers and minimal APIs. Several
checklist items are cross-cutting and must apply to every endpoint from one place:

- per-version OpenAPI documents (`API-02`, `API-03`);
- the `data + meta` success envelope (`API-05`);
- request validation before business logic (`API-04`);
- ProblemDetails for client errors such as 400, 404, 405 and 415 (`API-06`).

Events is the reference resource that later features copy (`API-01`), so the chosen style becomes the
pattern for every resource.

## Decision

- Use controllers with `[ApiController]`. Feature 001 has one: `EventsController` in `Controllers/V1`.
- Cross-cutting behaviour is registered once, as global MVC filters in `AddApi`:
  - `ValidationActionFilter` resolves `IValidator<T>` for every action argument and returns a 400
    ProblemDetails with camelCase field keys before the action runs. A `*Request` argument with no
    registered validator throws, so a missing validator fails tests instead of skipping validation.
  - `EnvelopeResultFilter` wraps every 2xx `ObjectResult` in `Envelope<T>`; `PagedResult<T>` becomes
    `data = items` plus paging in `meta`.
- `[ApiController]` model-binding failures go through `ModelBindingProblemFactory`, so they use the
  same 400 shape as the validation filter.
- Request DTOs and their FluentValidation validators live in the Api layer (R4). The
  `FluentValidation.AspNetCore` auto-validation package is deprecated, so the filter replaces it.
- Actions return plain models. They never build envelopes or error bodies themselves.

## Alternatives considered

- Minimal APIs with endpoint filters. Viable, but the envelope and validation would need per-group
  filter wiring, and per-version OpenAPI with Asp.Versioning is less proven there.
- Validators on Application commands (R4): validation would run after DTO mapping, not "before
  business logic" at the HTTP boundary.

## Consequences

Positive:

- Asp.Versioning.Mvc and its ApiExplorer integration produce one OpenAPI document per version (see
  [0008](0008-swashbuckle-with-asp-versioning.md)).
- A new controller gets validation, envelope and error mapping with no extra wiring.
- `[ApiController]` gives client-error ProblemDetails (400/404/405/415) for free.

Negative / trade-offs:

- MVC has more startup and per-request overhead than minimal APIs. Not significant at MVP volumes.
- Health endpoints are mapped with `MapHealthChecks`, outside MVC, so the filters do not apply to them.
  This is intended: health responses are exempt from the envelope (`API-05`).
- Do not mix in minimal-API endpoints for `/api/*` routes; they would bypass the global filters.

For later features:

- Each new resource adds a controller in `Controllers/V1` with `[ApiController]`, `[ApiVersion("1.0")]`
  and `[Route("api/v{version:apiVersion}/<kebab-case-plural>")]`, request DTOs with validators in
  `Contracts/<Resource>/`, and `[ProducesResponseType<Envelope<T>>]` for the documented success type.
- List endpoints use `[AllowedQueryParameters(...)]` so unknown query parameters get a 400 (R17).

## Implementation

- [EventsController.cs](../../backend/src/Acme.Ticketing.Api/Controllers/V1/EventsController.cs)
- [Api DependencyInjection.cs](../../backend/src/Acme.Ticketing.Api/DependencyInjection.cs) (`AddControllers` and global filters)
- [ValidationActionFilter.cs](../../backend/src/Acme.Ticketing.Api/Infrastructure/ValidationActionFilter.cs)
- [EnvelopeResultFilter.cs](../../backend/src/Acme.Ticketing.Api/Infrastructure/EnvelopeResultFilter.cs)
- [Envelope.cs](../../backend/src/Acme.Ticketing.Api/Infrastructure/Envelope.cs)
- [ModelBindingProblemFactory.cs](../../backend/src/Acme.Ticketing.Api/Infrastructure/ModelBindingProblemFactory.cs)
- [AllowedQueryParametersAttribute.cs](../../backend/src/Acme.Ticketing.Api/Infrastructure/AllowedQueryParametersAttribute.cs)
- [Contracts/Events/](../../backend/src/Acme.Ticketing.Api/Contracts/Events/) (request DTOs and validators)
- [ErrorFormatTests.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/Observability/ErrorFormatTests.cs)
- [CreateEventTests.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/Events/CreateEventTests.cs)
