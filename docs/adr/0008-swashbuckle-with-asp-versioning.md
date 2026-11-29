# 0008. Swashbuckle with Asp.Versioning for versioned API docs

- Status: Accepted
- Date: 2026-11-29
- Feature: 001-foundation-events-crud
- Related: R11, R2; API05, API09, API-02, API-03, API-06; FR-018

## Context

The API is code-first (`API09`) and documented with OpenAPI and Swagger UI (`API05`). URLs are
versioned (`/api/v1/...`, `API-02`), and `API-03` requires one document per version, error responses
in the documents, and docs hidden in Production unless enabled. Authentication arrives in 002, but the
document should already show where a token will go.

The frontend apps (features 008–010) will generate their API client from this document.

## Decision

- Versioning: `Asp.Versioning.Mvc` + `Asp.Versioning.Mvc.ApiExplorer` 10.2.1.
  - Routes are `api/v{version:apiVersion}/<resource>`, read with `UrlSegmentApiVersionReader`.
  - `DefaultApiVersion = 1.0`, `ReportApiVersions = true` (the `api-supported-versions` header).
  - ApiExplorer groups are named `v1`, `v2`, ... and the version is substituted in the URL.
- Documents: `Swashbuckle.AspNetCore` 10.3.1 (SwaggerGen + SwaggerUI), which uses Microsoft.OpenApi 2.x.
  - One document per ApiExplorer group, at `/swagger/{group}/swagger.json`; v1 is
    `/swagger/v1/swagger.json`.
  - Swagger UI at `/swagger` with a version drop-down.
  - `ProblemDetailsOperationFilter` adds `application/problem+json` responses for
    400/404/405/409/413/415/500/504 to every operation.
  - Success responses are documented with `[ProducesResponseType<Envelope<T>>]`; custom schema IDs give
    readable names such as `EventResponseEnvelope`.
  - A `Bearer` (JWT) security scheme is defined but applied to no operation.
- Docs are mapped only in Development or when `ApiDocs:Enabled=true` (FR-018).

## Alternatives considered

- `Microsoft.AspNetCore.OpenApi` (built-in) with Swagger UI only: workable, but wiring per-version
  documents with Asp.Versioning is less documented.
- Scalar: `API05` names Swagger UI.

## Consequences

Positive:

- Adding a version is mostly declarative: a controller with `[ApiVersion("2.0")]` produces a `v2`
  group, and both the document and the UI entry appear through `IApiVersionDescriptionProvider`.
- Every operation documents the shared error format, so generated clients know the ProblemDetails
  shape.
- An integration test checks that the docs are served in Development, hidden in Production by
  default, and that every v1 endpoint documents the ProblemDetails errors.

Negative / trade-offs:

- Swashbuckle 10 uses Microsoft.OpenApi 2.x, which changed namespaces and model types
  (`using Microsoft.OpenApi;`, no `Microsoft.OpenApi.Models`). Older samples and filters written for
  Swashbuckle 6 do not compile as-is.
- Two third-party packages (Asp.Versioning, Swashbuckle) must move together with major ASP.NET Core
  releases.
- The ProblemDetails filter adds all eight error responses to every operation, even where one cannot
  occur (for example 409 on a GET).

For later features:

- Feature 002 applies the `Bearer` scheme to operations (a security requirement) when authentication
  is added, and documents the error statuses it introduces (401, 403, and 429 from rate limiting).
- Features 008–010 generate the frontend client from `/swagger/v1/swagger.json`.

## Implementation

- [SwaggerSetup.cs](../../backend/src/Acme.Ticketing.Api/OpenApi/SwaggerSetup.cs)
- [ProblemDetailsOperationFilter.cs](../../backend/src/Acme.Ticketing.Api/OpenApi/ProblemDetailsOperationFilter.cs)
- [ApiDocsOptions.cs](../../backend/src/Acme.Ticketing.Api/Options/ApiDocsOptions.cs)
- [Api DependencyInjection.cs](../../backend/src/Acme.Ticketing.Api/DependencyInjection.cs) (`AddApiVersioning`)
- [EventsController.cs](../../backend/src/Acme.Ticketing.Api/Controllers/V1/EventsController.cs) (`[ApiVersion]`, route, `ProducesResponseType`)
- [Acme.Ticketing.Api.csproj](../../backend/src/Acme.Ticketing.Api/Acme.Ticketing.Api.csproj)
- [Directory.Packages.props](../../backend/Directory.Packages.props)
- [ApiDocsTests.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/OpenApi/ApiDocsTests.cs)
- [EventsOpenApiTests.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/OpenApi/EventsOpenApiTests.cs): the five event operations, envelope and ProblemDetails schemas, camelCase query parameters, and no domain types in the document
