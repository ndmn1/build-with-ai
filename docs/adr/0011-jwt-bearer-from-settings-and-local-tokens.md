# 0011. JWT bearer authentication from settings, with local tokens from dotnet user-jwts

- Status: Accepted
- Date: 2026-12-01
- Feature: 002-tenancy-auth-audit
- Related: R23, R24, R25, R35; I01, SEC-01, SEC-05, CB-04, CB-05; FR-101–FR-106, FR-125, SC-108

## Context

Feature 001 served every endpoint anonymously. Feature 002 makes the API a resource server: every
`/api/v1` operation needs a credential issued by the organizer's identity provider (`I01`: pluggable
JWT / OIDC). Switching provider must be a settings change, developers must get working tokens locally
in minutes (SC-108), and no local signing key may ever reach a deployed environment. A refusal must not
reveal anything about the token (FR-125).

## Decision

- One scheme, `Bearer`, from `Microsoft.AspNetCore.Authentication.JwtBearer`, registered with
  `AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer()`. The handler binds the
  framework's own section `Authentication:Schemes:Bearer` (`Authority`, `ValidAudiences`, `ValidIssuer`,
  `RequireHttpsMetadata`, `SigningKeys`).
- Code post-configures only what settings can't express: `MapInboundClaims = false`, the name and role
  claim types and the clock skew from `Identity:*` (default 60 s), all four `Validate*` flags,
  `RequireExpirationTime`, `RequireSignedTokens`, and `IncludeErrorDetails = false`.
- `OnTokenValidated` fails a token whose user-identifier claim is missing, blank or longer than 100
  characters (the actor columns): the service can't tell who is calling, so it is a 401.
- `OnChallenge` sends `WWW-Authenticate: Bearer error="invalid_token"` for a rejected token and a bare
  `Bearer` without one; never an error description.
- Claim names are settings (`Identity:Claims:UserId|DisplayName|Tenant|Roles`, defaults `sub`, `name`,
  `tenant_id`, `role`). Email claims are never read.
- `JwtBearerSettings`, a typed mirror of the section, is validated at startup: at least one audience;
  outside Development and Testing an absolute `https` `Authority`, no `SigningKeys` and
  `RequireHttpsMetadata = true`. `IdentityOptions` is validated too (non-empty names, skew 0–300 s).
- Local tokens come from `dotnet user-jwts`. It writes a per-developer key to the Api project's user
  secrets; `appsettings.Development.json` holds only `ValidIssuer: dotnet-user-jwts` and the audience.
- Integration tests sign tokens with a fixed test key (`TestTokens`) supplied through the same settings
  path in Development/Testing hosts, and in code (`PostConfigure<JwtBearerOptions>` with a static
  configuration) for Production/Staging hosts, whose validated settings stay as production sees them.
- Readiness does not depend on the identity provider; signing keys are fetched lazily and cached.

## Alternatives considered

- A custom `Auth:Authority` / `Auth:Audience` section: duplicates the framework binding and breaks
  `dotnet user-jwts`.
- Hosting an identity provider (OpenIddict, Duende): the service is a resource server; identity lives in
  the provider (spec assumption).
- A Keycloak container for local tokens: heavier first run and a second technology to learn; can be
  added later as a Compose profile.
- A development-only token endpoint: an unauthenticated token mint inside the service is a production
  risk even behind an environment check.

## Consequences

Positive:

- Changing provider (Keycloak, Entra ID, Cognito, Auth0) is configuration only, including claim names.
- Local credentials take one command per role; nothing secret is committed (`CB-05`).
- A deployment that forgets the authority, or carries a development key, does not start.

Negative / trade-offs:

- Token revocation before expiry is not checked (no introspection); tokens should be short-lived.
- `IdentityModelEventSource.ShowPII` stays off, so signature failures are hard to debug from logs; the
  reason is visible only with a debugger or by enabling PII logging locally.

## Implementation

- [AuthenticationSetup.cs](../../backend/src/Acme.Ticketing.Api/Security/AuthenticationSetup.cs)
- [JwtBearerSettings.cs](../../backend/src/Acme.Ticketing.Api/Security/JwtBearerSettings.cs)
- [IdentityOptions.cs](../../backend/src/Acme.Ticketing.Api/Security/IdentityOptions.cs)
- [RequestIdentityMiddleware.cs](../../backend/src/Acme.Ticketing.Api/Security/RequestIdentityMiddleware.cs)
- [CurrentUser.cs](../../backend/src/Acme.Ticketing.Application/Identity/CurrentUser.cs)
- [appsettings.json](../../backend/src/Acme.Ticketing.Api/appsettings.json), [appsettings.Development.json](../../backend/src/Acme.Ticketing.Api/appsettings.Development.json)
- [AuthenticationTests.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/Security/AuthenticationTests.cs)
- [TestTokens.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/Infrastructure/TestTokens.cs), [ApiFactory.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/Infrastructure/ApiFactory.cs)
- [StartupValidationTests.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/Configuration/StartupValidationTests.cs)
