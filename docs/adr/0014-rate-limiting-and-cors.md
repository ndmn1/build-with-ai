# 0014. Built-in rate limiting per user or address, and an allow-list CORS policy

- Status: Accepted
- Date: 2026-12-01
- Feature: 002-tenancy-auth-audit
- Related: R32, R33, R35; API07.RATE, API07.CORS, API-11, API-12; FR-119–FR-123, SC-105, SC-106

## Context

One script must not be able to starve other users (`API-11`), anonymous credential guessing must be
limited too (clarification: rejected credentials count as anonymous), and health checks must never be
limited (FR-121). Browsers may call the API only from configured websites, and "any website with the
user's credentials" must be impossible to configure (`API-12`, FR-123). The frontends (008–010) use a
backend-for-frontend (`FE07`), so direct browser calls are the exception.

## Decision

Rate limiting:

- ASP.NET Core's built-in rate limiter, one `GlobalLimiter`: a `PartitionedRateLimiter` keyed
  `user:<sub>` when the request identity is set (a valid credential), otherwise
  `ip:<remote address>` (`ip:unknown` when absent). Each partition is a fixed window, `QueueLimit = 0`.
  Defaults: 100 / 60 s per user, 30 / 60 s per address (`RateLimiting:*`, validated 1–100 000 permits,
  1–3 600 s).
- `UseRateLimiter()` runs after authentication and the request identity, before authorization: valid
  users get their own partition, while anonymous floods are cut before 401 work and before the
  organizer lookup.
- `OnRejected` writes 429, `Retry-After` in whole seconds and ProblemDetails
  (`Too many requests`, a detail naming the seconds, `traceId`, `correlationId`) through
  `IProblemDetailsService`. The request never reaches MVC: no business logic and no audit record.
- Health endpoints are mapped with `.DisableRateLimiting()`. The client address is the connection
  address after `UseForwardedHeaders`, which trusts only `ForwardedHeaders:KnownNetworks`.

CORS:

- One default policy from `Cors:AllowedOrigins` (default empty: no origin), `Cors:AllowCredentials`
  (default false) and `Cors:PreflightMaxAgeSeconds` (default 600). Methods `GET, POST, PUT, DELETE`;
  request headers `Authorization, Content-Type, X-Correlation-ID`; exposed headers
  `X-Correlation-ID, Location, Retry-After, api-supported-versions`.
- Listed origins are matched by a predicate rather than `WithOrigins`, so every CORS response carries
  `Vary: Origin` even with one listed origin.
- Startup fails on an origin that is not a bare `http`/`https` origin, and on `*` together with
  `AllowCredentials = true` (the message names both keys). `*` without credentials is accepted but
  discouraged in the README.
- `UseCors()` runs right after routing, before authentication and the limiter: a preflight from any
  origin is answered (with or without permission headers) and is never a 401, never counted and never
  logged as an error.

## Alternatives considered

- Sliding window or token bucket: smoother, but the spec describes a window that resets and asks for the
  wait time, which a fixed window reports exactly.
- AspNetCoreRateLimit: third-party and superseded by the built-in limiter.
- Per-organizer limits: not requested; per-user limits already stop one script.
- Per-endpoint CORS policies: no need yet. Reflecting any origin with credentials: forbidden by `API-12`.

## Consequences

Positive:

- No new package; both are part of the shared framework.
- Stricter per-endpoint limits (purchase in 004) are an `[EnableRateLimiting("...")]` away.
- The partition key function is the seam for a shared Redis-backed limiter (`INT-04`, Phase 2).

Negative / trade-offs:

- Counters are per instance: with N instances a user can make up to N times the limit.
- Users behind one NAT share the anonymous limit until they sign in.
- Fixed windows allow a burst of up to twice the limit across a window boundary.

## Implementation

- [RateLimitingSetup.cs](../../backend/src/Acme.Ticketing.Api/Security/RateLimitingSetup.cs), [RateLimitingOptions.cs](../../backend/src/Acme.Ticketing.Api/Security/RateLimitingOptions.cs)
- [CorsSetup.cs](../../backend/src/Acme.Ticketing.Api/Security/CorsSetup.cs), [CorsOptions.cs](../../backend/src/Acme.Ticketing.Api/Security/CorsOptions.cs)
- [Api DependencyInjection.cs](../../backend/src/Acme.Ticketing.Api/DependencyInjection.cs) (pipeline order, health exemptions)
- [ProblemDetailsOperationFilter.cs](../../backend/src/Acme.Ticketing.Api/OpenApi/ProblemDetailsOperationFilter.cs) (429 documented)
- [RateLimitingTests.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/Security/RateLimitingTests.cs), [CorsTests.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/Security/CorsTests.cs), [StartupValidationTests.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/Configuration/StartupValidationTests.cs)
