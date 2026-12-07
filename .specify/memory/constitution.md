<!--
Sync Impact Report (temporary; remove before commit)
Version change: 1.1.1 -> 1.2.0 (MINOR)
Trigger: INT-02, INT-04, INT-06, INT-07 promoted Deferred (Phase 2) -> Yes on 2026-12-05
  (backend-scaffold-checklist.md, CLAUDE.md, docs/compliance-report.md). Phase 1 count 54 -> 58.
Modified principles:
  - II. Tenant Isolation: adapters named explicitly (messaging, cache, notifications, real-time)
  - VI. Observable & Resilient Operations: four bullets added (messaging, cache, notifications,
    real-time); Covers line extended with INT-02, INT-04, INT-06, INT-07
Modified sections:
  - Technology Stack: Background & integrations row; deferred list now B05 and I03 only
  - Scope, Phasing & Delivery Workflow: 58 Phase 1 items; Phase 2 reduced to INT-05 and SEC-03;
    delivery features 011 (INT-04) and 012 (INT-02, INT-06, INT-07); roadmap updated
  - Governance: versioning note that promoting an item into Phase 1 is MINOR
Added sections: none
Removed sections: none
Follow-up TODOs: none. Scope of features 011 and 012 beyond the four items is set by
  /speckit-specify (CLAUDE.md planned-features table does not list them yet).
-->

# Acme.Ticketing Constitution

Acme.Ticketing is a multi-tenant event ticketing SaaS at MVP stage (`P01`–`P04`). Organizers
(tenants) create events, venues and ticket types and sell tickets; attendees buy tickets and
receive QR-code tickets; door staff and scanner apps check attendees in. The repository holds the
backend API in `backend/` and, from feature 008, three frontend apps in `web/` (`FE01`, `FE03`): an organizer portal, an attendee
storefront and a door check-in app.

This constitution is derived from these sources of truth: [configuration.md](../../configuration.md)
(the **Effective Answer** column only),
[backend-scaffold-checklist.md](../../backend-scaffold-checklist.md) and
[frontend-scaffold-checklist.md](../../frontend-scaffold-checklist.md) (the `Applies?` column). If
this document disagrees with them, they win and this document MUST be amended.

**ID convention.** Configuration IDs have no hyphen (`A01`, `API03`, `I04`). Checklist IDs have a
hyphen (`CB-03`, `API-05`, `SEC-06`). Both are cited unchanged. Note that `API05` (docs UI) and
`API-05` (success envelope) are different items.

## Core Principles

### I. Clean Architecture & One Composition Root

- The solution MUST follow Clean Architecture (`A01`) with projects
  `Acme.Ticketing.Domain`, `.Application`, `.Infrastructure` and `.Api` (`P02`). The backend
  solution, its projects (`backend/src`, `backend/tests`) and its .NET build files live in
  `backend/`, beside the frontend's `web/` (`FE03`).
- Dependencies MUST point inward: Api → Application → Domain; Infrastructure → Application,
  Domain. Domain MUST NOT reference any framework, ORM, database or cloud package.
- Each layer MUST expose exactly one `Add<Layer>()` registration method. `Program.cs` MUST only
  call these methods and MUST contain no individual service registrations (`CB-03`).
- Request DTO → command and entity → response DTO mapping MUST use a source-generated mapper
  (`A03`). Command → entity MUST go through the entity's domain factory or behaviour methods
  (for example `Event.Create(...)`, `event.Update(...)`), so domain invariants are always
  enforced. A generated mapper MUST NOT construct or mutate domain entities directly. Domain
  entities MUST NOT appear in API responses or OpenAPI schemas (`API-08`).
- The database provider is chosen by configuration (`D01` provider-neutral, PostgreSQL by
  default); provider-specific code MUST live only in Infrastructure (`DAT-02`).
- Cloud SDKs (`B08` AWS-compatible) MUST be used only in Infrastructure behind application
  interfaces, with local emulator endpoints in Development (`INT-08`).
- Architecture tests MUST enforce these dependency rules; adding a forbidden reference MUST fail
  the build (`TST-05`). Project structure, dependency direction and naming conventions MUST be
  documented in the README (`CB-02`).

Covers: `CB-02`, `CB-03`, `API-08`, `DAT-02`, `INT-08`, `TST-05`.

*Rationale:* the dependency rule keeps the domain testable and lets each Phase 2 adapter be added
behind an interface without touching existing layers.

### II. Tenant Isolation (NON-NEGOTIABLE)

- Multi-tenancy is a shared database with a `TenantId` column (`I04`).
- The current tenant MUST come from a validated token claim, never from a client-supplied
  header, query string or body field.
- Every tenant-owned entity MUST carry `TenantId`, and an EF Core global query filter MUST scope
  every query to the current tenant. Bypassing the filter requires an explicit, reviewed and
  tested justification.
- Every cache key, file path, background job, queued message, notification and real-time event
  MUST be tenant-scoped, including the adapters of features 011 and 012 and the Phase 2 adapters
  when they are added (`SEC-06`).
- Access to another tenant's or user's resource MUST return 404, not 403, so the resource's
  existence is not disclosed.
- For every protected endpoint, tests MUST cover: no token → 401, missing permission → 403,
  other tenant's resource → 404 (`TST-04`). Tenant A MUST NOT be able to read, update or list
  tenant B's data.

Covers: `SEC-06`, `TST-04`.

*Rationale:* a cross-tenant leak of attendee personal data or orders is the most severe failure
this product can have (`SEC02` = Financial / regulated).

### III. Secure by Default

- Authentication is pluggable JWT bearer / OIDC (`I01`), configured from settings (authority,
  audience). Every endpoint MUST require authentication unless it is explicitly marked public
  (`SEC-01`).
- Authorization is permission / policy-based (`I02`): a fallback policy requires an
  authenticated user; permissions are constants defined in one place; one policy per
  permission; handlers check resource ownership and tenant (`SEC-02`).
- No secret MAY appear in source, `appsettings*.json`, Dockerfiles or images. Locally, secrets
  come from user secrets plus a git-ignored `.env` with a documented example file (`DEV02`,
  `CB-05`). Deployed environments read secrets from AWS Secrets Manager (`SEC03`, `SEC-04`).
- Passwords, tokens, `Authorization` headers and personal data fields MUST be masked in logs;
  request and response bodies MUST NOT be logged by default (`SEC-05`).
- CI MUST scan for vulnerable packages and leaked secrets; High or Critical findings fail the
  build (`SEC-08`).
- Rate limiting per user / client (IP for anonymous) from configuration, returning 429 with
  `Retry-After` (`API-11`). CORS allows only configured origins and never "any origin" with
  credentials (`API-12`). HTTPS redirect and HSTS outside Development, `nosniff`,
  `Cache-Control: no-store` on authenticated responses, and a maximum request body size and
  request timeout MUST be configured (`API-13`).
- Payment card data MUST NOT be stored; payments go through the provider sandbox (`SEC02`).

Covers: `SEC-01`, `SEC-02`, `SEC-04`, `SEC-05`, `SEC-08`, `CB-05`, `API-11`, `API-12`, `API-13`.

### IV. Audit Trail & Data Integrity

- Audited actions (at minimum: order refunds, price changes, user and permission management)
  MUST write an audit row with actor, action, entity, entity ID, time, outcome and correlation
  ID **in the same database transaction** as the change. Audit rows are append-only: no update
  or delete path MAY exist for them (`SEC04`, `SEC-07`).
- A shared data-access base MUST provide GetById, paged List, Add, Update, Delete and Exists,
  plus a unit of work; every method accepts a `CancellationToken`. Feature-specific queries live
  in feature repositories (`D02` ORM, `DAT-01`).
- Every entity MUST derive from a base with a UUID v7 ID (`D04`), automatically filled
  CreatedAt/By and UpdatedAt/By (`D06`), and an optimistic concurrency token (`D07`). A stale
  update MUST return 409 (`DAT-04`).
- Delete strategy is per entity (`D05`): soft delete for Events and Orders, hard delete for the
  rest. Soft-deleted rows are excluded by a global filter.
- Primary keys, foreign keys, unique indexes, NOT NULL and max lengths MUST be defined in
  mappings and present in migrations; a constraint violation MUST map to 409 (`DAT-05`).
- Schema changes MUST use ORM migrations in source control (`D03`), MUST be backward
  compatible, and MUST NOT be applied automatically at startup in Production (`DAT-03`).
- Development seed data MUST be idempotent and run only in Development and tests (`DAT-06`).

Covers: `SEC-07`, `DAT-01`, `DAT-03`, `DAT-04`, `DAT-05`, `DAT-06`.

*Rationale:* ticket sales peak sharply (`P04` = Moderate). Concurrency tokens and constraints
prevent overselling, and a transactional audit trail is required for financial operations.

### V. Uniform API Contract

- The API is REST (`API01`), code-first (`API09`), versioned by URL path `/api/v1/...`
  (`API02`, `API-02`) with kebab-case, plural-noun resources, nesting at most two levels for real
  ownership, and no verbs except explicit non-CRUD actions (`API10`, `API-14`).
- HTTP semantics MUST be correct: GET/HEAD safe, PUT/DELETE idempotent, PATCH partial; 201 with
  `Location` on create; 204 with no body where appropriate; 405 with `Allow`. A 200 response MUST
  NOT carry an error (`API-15`).
- Every successful JSON response MUST use the standard `data + meta` envelope (`API03`), produced
  by one shared helper or filter, never hand-built per endpoint. Exempt: 204, 304, HEAD,
  redirects, file/stream downloads and health endpoints (`API-05`).
- Every error MUST be ProblemDetails (RFC 9457, `API04`) with `traceId` and `correlationId`,
  covering 400, 401, 403, 404 (including unknown routes), 405, 409, 412, 415, 422, 429 and 500,
  including errors raised by middleware (`API-06`).
- One central exception handler MUST map exception types to status codes, log each error once
  with its correlation ID, and hide stack traces, SQL and internal messages outside Development
  (`API-07`).
- Every request DTO MUST be validated with FluentValidation (`API06`) before reaching business
  logic, returning 400 with field errors. Business rules are also enforced in the Domain
  (`API-04`).
- Collection endpoints MUST paginate (`API07.PAG`, `API08` = Both: offset for admin lists,
  cursor for the public event feed and check-in history), default page size 20, max 100, stable
  order with ID tie-break. Filter and sort fields are allow-listed; unknown fields return 400
  (`API07.FLT`, `API-09`).
- High-impact operations (order creation, payment, booking) MUST accept an `Idempotency-Key`:
  replay returns the stored response, same key with a different body returns 422, concurrent
  duplicate returns 409; keys are retained 24 h by default (`API07.IDEM`, `API-10`).
- An OpenAPI document per version with security scheme and error responses MUST be served via
  Swagger UI with a version selector, disabled in Production unless approved (`API05`, `API-03`).
- Events is the reference CRUD resource (`A02`): Create, Get by ID, List, Update and Delete
  through every layer, with tests. Later resources follow its pattern (`API-01`).

Covers: `API-01`, `API-02`, `API-03`, `API-04`, `API-05`, `API-06`, `API-07`, `API-09`,
`API-10`, `API-14`, `API-15`.

### VI. Observable & Resilient Operations

- Application code MUST log only through `ILogger<T>` with structured message templates (no
  string interpolation). Serilog (`O01`) is configured once at startup (`OBS-01`).
- Middleware MUST read or generate `X-Correlation-ID` (`O03`), add it to the log scope, return
  it in the response, forward it on outbound HTTP calls and messages, and include it in error
  responses (`OBS-02`).
- Logs outside Development MUST be JSON with timestamp, level, message, correlationId, traceId,
  userId, environment and version; framework noise at Warning (`OBS-03`).
- Health checks MUST include liveness (process only) and readiness (database and other
  dependencies), with detailed output only for internal callers (`O04`, `OBS-04`).
- OpenTelemetry (`O02`) MUST instrument incoming HTTP, outgoing HTTP and database calls, with the
  exporter configured by settings (`OBS-05`).
- Every async call MUST forward the `CancellationToken`; the build MUST fail when one is not
  forwarded. A shutdown timeout MUST be configured so in-flight work completes or stops safely
  (`OBS-06`).
- Background work runs as an in-process hosted service (`B01`): own DI scope per run,
  correlation ID in logs, retry limit, tenant-scoped, clean stop on shutdown (`INT-01`).
- External systems (`B03`) MUST be called through a typed HTTP client behind an application
  interface: config-driven base URL and credentials, timeout, retry only for safe calls, circuit
  breaker, provider errors mapped to application errors, and a fake for tests (`INT-03`).
- Messaging (`B02` RabbitMQ) MUST use a publisher and consumer behind an application interface,
  so AWS SQS / SNS can replace it. Every message MUST carry messageId, correlationId, type,
  version and occurredAt. Consumers MUST be idempotent (the same message delivered twice is
  processed once), failed messages MUST go to a dead-letter queue, and the broker MUST run
  locally in Docker Compose (`INT-02`).
- Caching (`B04` in-memory + Redis) MUST sit behind an application interface. Every entry MUST
  have an explicit TTL, keys MUST follow `{module}:{entity}:{id}` with the tenant included
  (principle II), and a write MUST invalidate the cached value (`INT-04`).
- Notifications (`B06` Email + SMS) SHOULD use one `INotificationSender` per channel, sent from a
  background job, with templates outside code and failures retried without blocking or failing
  the request. Providers are fakes locally (`INT-06`).
- Real-time (`B07` SignalR) endpoints MUST require authentication, events MUST be filtered by
  user and tenant so a client receives only its own events, and a backplane MUST be configured
  when more than one instance runs (`INT-07`).

Covers: `OBS-01`, `OBS-02`, `OBS-03`, `OBS-04`, `OBS-05`, `OBS-06`, `INT-01`, `INT-02`, `INT-03`,
`INT-04`, `INT-06`, `INT-07`.

### VII. Verified Quality & Delivery

- The solution targets the current .NET LTS (`L01`, `L02`) with the SDK pinned in `global.json`,
  and MUST build and run with the README commands from a fresh clone (`CB-01`).
- Settings MUST be bound to typed options and validated at startup; a missing or invalid
  required value MUST stop startup with a clear message (`CB-04`).
- `dotnet format` (`T06`) MUST pass in CI (`CB-06`). Roslyn analyzers (`T07`) MUST be enabled in
  every project with nullable enabled and warnings as errors; the build MUST report 0 warnings
  (`L04`, `CB-07`).
- Package versions MUST be managed centrally (`Directory.Packages.props`) and locked; project
  files carry no version attributes (`CB-08`).
- Unit tests use xUnit + NSubstitute (`T01`, `T02`, `TST-01`). Coverage MUST be collected on
  every run and published; line coverage on Domain + Application MUST be at least 80 % (`T05`,
  `TST-02`).
- Integration tests MUST start the real app with Testcontainers (`T03`) and cover CRUD,
  authentication, the error format and migrations (`TST-03`).
- One command (Docker Compose, `DEV01`) MUST start only the selected local dependencies
  (`DEL-01`).
- A multi-stage Docker image (`DEV03`) MUST be built only after build and tests pass: minimal
  pinned base image, non-root user, no secrets, `.dockerignore`, tagged with the commit SHA
  (`DEL-02`).
- The README MUST cover prerequisites, run, test, a configuration table and the project
  structure; `docs/architecture.md` MUST contain a diagram and ADRs (`DEL-05`).
- `docs/compliance-report.md` MUST list every `Applies?: Yes` item with its status, implementing
  files and covering tests, and MUST be updated whenever an item is completed (`OPS-04`).
- An item is done only when its checklist **How to verify** step passes.

Covers: `CB-01`, `CB-04`, `CB-06`, `CB-07`, `CB-08`, `TST-01`, `TST-02`, `TST-03`, `DEL-01`,
`DEL-02`, `DEL-05`, `OPS-04`.

### VIII. Frontend Apps

Applies to features 008 onward and to any change under `web/`. Backend-only features mark it N/A.

- The three apps (`FE01`) are Next.js with the App Router and TypeScript in strict mode (`FE02`).
  They live in this repository under `web/` (`FE03`), as a pnpm workspace (`FE05`): apps in
  `web/apps/*`, shared code (API client, UI kit, configuration) in `web/packages/*`. The lockfile is
  committed and the Node LTS version is pinned.
- The door check-in app is an installable progressive web app that scans QR codes with the device
  camera (`FE04`).
- Apps MUST use only the public `/api/v1` contract. They MUST NOT access the database, backend
  internals or another tenant's data. The API client MUST be generated from the backend OpenAPI
  document (`FE06`), and CI MUST fail when the committed client is out of date. The client MUST
  unwrap the `data + meta` envelope and surface ProblemDetails (including field `errors` and
  `correlationId`) to the UI, matching principle V.
- Authentication MUST use a backend-for-frontend (`FE07`): the Next.js server runs the OIDC flow
  against the `I01` provider and holds the tokens, and the browser gets only an httpOnly, Secure,
  SameSite session cookie. Access or refresh tokens MUST NOT be readable by browser JavaScript or
  stored in web storage. The tenant still comes only from the validated token on the API side
  (principle II); the frontend never sends a tenant identifier the API trusts.
- Client-side server state (caching, refetching, mutations, invalidation) MUST use TanStack Query
  over the generated client (`FE13`). Components MUST NOT call `fetch` against the API directly.
  Server Components may load initial data through the BFF.
- UI is built from one shared UI kit on shadcn/ui + Tailwind CSS (`FE08`).
- Tests: Vitest + Testing Library for units and components, and Playwright for end-to-end
  journeys against the API (`FE09`). ESLint + Prettier MUST pass in CI, with lint warnings failing
  the build (`FE10`).
- Each app ships as a container image built from Next.js standalone output: multi-stage, minimal
  pinned base, non-root user, no secrets, tagged with the commit SHA, built only after lint and
  tests pass (`FE11`, mirroring `DEL-02`).
- Every app MUST meet WCAG 2.2 AA (`FE12`). Automated axe checks MUST run in the Playwright tests,
  and a serious or critical violation fails the build.

Covers: `WEB-01`–`WEB-38` from [frontend-scaffold-checklist.md](../../frontend-scaffold-checklist.md)
(configuration `FE01`–`FE13`). Each `WEB-` item is done only when its How to verify step passes.

*Rationale:* one repository keeps the API and its clients in step, a generated client turns
contract drift into a build failure, and a backend-for-frontend keeps tokens out of reach of
browser scripts, which matters for financial and personal data (`SEC02`).

## Technology Stack & Effective Configuration

Plans MUST take technical choices from these Effective Answers and MUST NOT introduce
alternatives without amending configuration.md first.

| Area | Decision (Effective Answer) |
|---|---|
| Language / runtime / framework | C# / .NET current LTS, ASP.NET Core Web API, strict compiler (`L01`–`L04`) |
| Architecture | Clean Architecture; source-generated mapper (Mapperly) (`A01`, `A03`) |
| Modules | Events (sample CRUD), Venues, TicketTypes, Orders, Tickets, CheckIns (`A02`) |
| API | REST, `/api/v1`, code-first, kebab-case, `data + meta` envelope, ProblemDetails, OpenAPI + Swagger UI, FluentValidation (`API01`–`API10`) |
| API features | Pagination (offset + cursor), filtering & sorting, idempotency keys, rate limiting, CORS (`API07.*`, `API08`) |
| Data | Provider-neutral (PostgreSQL default), EF Core, ORM migrations, UUID v7, per-entity delete, CreatedAt/By + UpdatedAt/By, optimistic concurrency (`D01`–`D07`) |
| Identity | Pluggable JWT / OIDC, permission / policy-based, shared DB + `TenantId` (`I01`, `I02`, `I04`) |
| Background & integrations | In-process hosted worker, typed HTTP client, RabbitMQ messaging, in-memory + Redis cache, Email + SMS notifications, SignalR real-time, AWS-compatible cloud behind interfaces (`B01`–`B04`, `B06`–`B08`); messaging, cache, notifications and real-time are delivered in features 011 and 012 |
| Observability | Serilog, OpenTelemetry (OTLP), `X-Correlation-ID`, liveness + readiness (`O01`–`O04`) |
| Testing & quality | xUnit, NSubstitute, Testcontainers, unit + integration + architecture tests, coverage ≥ 80 % on Domain + Application, `dotnet format`, Roslyn analyzers (`T01`–`T07`) |
| Delivery | Docker Compose, user secrets + git-ignored `.env`, multi-stage Dockerfile (`DEV01`–`DEV03`) |
| Security | Financial / regulated data, AWS Secrets Manager, audit trail on (`SEC02`–`SEC04`) |
| Frontend apps | Organizer portal, attendee storefront, door check-in app (PWA) in `web/` (`FE01`, `FE03`, `FE04`) |
| Frontend stack | Next.js (App Router) + TypeScript strict, pnpm workspaces, shadcn/ui + Tailwind CSS (`FE02`, `FE05`, `FE08`) |
| Frontend integration & auth | Client generated from the backend OpenAPI document, TanStack Query for client-side server state; backend-for-frontend with httpOnly session cookie (`FE06`, `FE07`, `FE13`) |
| Frontend quality & delivery | Vitest + Testing Library + Playwright, ESLint + Prettier, WCAG 2.2 AA with axe, container image from standalone output (`FE09`–`FE12`) |
| Frontend requirements | `WEB-01`–`WEB-38` in frontend-scaffold-checklist.md, delivered in 008–010 |

Decided but deferred (Phase 2): S3-compatible storage / MinIO (`B05`), OAuth2 client credentials
(`I03`).

## Scope, Phasing & Delivery Workflow

**Phase 1 (build and verify now):** the 58 checklist items with `Applies?: Yes`, mapped to
principles I–VII above. They are the 54 original items plus four promoted from Phase 2 on
2026-12-05: `INT-04` cache, delivered by feature 011, and `INT-02` queue / messaging, `INT-06`
notifications and `INT-07` real-time, delivered by feature 012. Until its feature starts, a
promoted item MUST NOT be implemented, and existing code MUST keep the seam described in
`docs/integrations.md`.

**Phase 2 (deferred, design for it now):** `INT-05` object storage and `SEC-03`
service-to-service auth. These MUST NOT be implemented yet. Code MUST leave a seam for each, so it
can be added later as an Infrastructure implementation of an application interface without
changing existing Domain, Application or Api code. Phase 2 work starts after feature 007.

**Phase 3 (deferred, needs a deployed environment):** `TST-06` end-to-end smoke tests, `OPS-01`
deployment & migration strategy, `OPS-02` backup & restore, `OPS-03` alerts & runbooks. The
`OPS` items MAY be delivered as documentation only.

**Not applicable:** `API-16`, because the API is code-first (`API09`).

**Feature roadmap:** 001 Foundation + Events CRUD; 002 Multi-tenancy, auth, audit trail;
003 Venues + ticket types; 004 Orders (idempotent purchase, seat concurrency, payment sandbox);
005 Background workers; 006 Check-in; 007 Docs and compliance report; 011 Cache (`INT-04`);
012 Messaging, notifications and real-time (`INT-02`, `INT-06`, `INT-07`).

**Frontend (after 007):** 008 Frontend foundation + organizer portal; 009 Attendee storefront;
010 Door check-in app. The order between these and Phase 2 is decided when 007 is done. Their
requirements are the `WEB-` items in frontend-scaffold-checklist.md, scheduled per its Scheduling
table, and `docs/compliance-report.md` MUST list them once 008 starts.

**Workflow.** Each feature goes through the full Spec Kit cycle: specify → clarify → plan →
(checklist) → tasks → analyze → implement → converge, repeating implement and converge until
converged. `spec.md` describes what and why, with no technology. `plan.md` takes its choices from
the Effective Answers and MUST include a Constitution Check against principles I–VIII (VIII is N/A
for backend-only features). The user
reviews each artifact before the next step, and each step is committed using the commit format
in CLAUDE.md (enforced by `.githooks/commit-msg`).

## Governance

- This constitution binds every Spec Kit command and every change in the repository. Where it
  conflicts with other guidance, it takes precedence, except over configuration.md,
  backend-scaffold-checklist.md and frontend-scaffold-checklist.md, which are its sources of
  truth.
- If the sources and this constitution disagree, work MUST stop and the user MUST be told. The
  constitution is then amended with `/speckit-constitution`; a silent choice between them is not
  allowed.
- When a configuration Effective Answer changes, the `Triggered by` condition of every checklist
  item referencing it MUST be re-checked, its `Applies?` updated, and this constitution amended.
- IDs (`P01`, `API07.IDEM`, `SEC-06`, …) MUST stay stable across all documents.
- Versioning follows semantic versioning: MAJOR for removing or redefining a principle or moving
  an item out of Phase 1; MINOR for a new principle, section, materially expanded guidance, or
  promoting an item into Phase 1; PATCH for clarifications and wording.
- Compliance review: every `plan.md` Constitution Check, `/speckit-analyze` run and code review
  MUST verify compliance with principles I–VIII. Any justified deviation MUST be recorded in the
  plan's Complexity Tracking table. `docs/compliance-report.md` is the running record (`OPS-04`).

**Version**: 1.2.0 | **Ratified**: 2026-11-29 | **Last Amended**: 2026-12-05
