# Frontend Project Scaffold Checklist

Requirements for the three frontend apps in `web/` (configuration.md section 12, `FE01`–`FE13`).
Same format as [backend-scaffold-checklist.md](backend-scaffold-checklist.md): each item has a
Level, a `Triggered by` condition that refers to configuration IDs, and an `Applies?` status.

- **IDs** use the `WEB-` prefix, so they can't be confused with configuration IDs (`FE01`) or
  backend checklist IDs (`CB-01`).
- **Scheduling**: frontend items are built in features 008–010 (see the table at the end), not in
  backend Phase 1. An item is done only when its **How to verify** step passes.
- **Examples** use the chosen baseline: Next.js (App Router) + TypeScript, pnpm workspaces,
  TanStack Query, shadcn/ui + Tailwind CSS, Vitest + Testing Library + Playwright.

**Status: draft**, pending user review.

## 1. Workspace & codebase

### WEB-01 — Has the frontend workspace initialized

**Requirement details:** pnpm workspace under `web/` with `apps/*` and `packages/*`. Node LTS pinned (`.nvmrc` + `engines`) and pnpm pinned (`packageManager` field). Lockfile committed. Install and build each work with one command.

**Example (baseline profile: Next.js / pnpm):**

```text
web/pnpm-workspace.yaml → packages: ["apps/*", "packages/*"]
web/package.json → "packageManager": "pnpm@<pinned>", "engines": { "node": "<LTS>" }
pnpm install --frozen-lockfile && pnpm -r build
```

**How to verify:** Fresh clone installs with `--frozen-lockfile` and builds every app with the web README commands.

**Level:** MUST  
**Triggered by:** FE01 ≠ "None"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### WEB-02 — Has frontend structure / conventions

**Requirement details:** Apps `organizer-portal`, `storefront`, `check-in` in `web/apps/`. Shared packages `api-client`, `ui`, `config` (ESLint, TypeScript, Tailwind presets) in `web/packages/`. File, component, route and hook naming written in `web/README.md`.

**Example (baseline profile: Next.js / pnpm):**

```text
web/apps/organizer-portal   web/apps/storefront   web/apps/check-in
web/packages/api-client     web/packages/ui       web/packages/config
Components PascalCase.tsx; hooks useX.ts; routes kebab-case folders
```

**How to verify:** The `web/README.md` structure tree matches the repository.

**Level:** MUST  
**Triggered by:** FE01 ≠ "None" AND FE03 = "Same repository (`web/` folder)"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### WEB-03 — Has package boundaries enforced

**Requirement details:** Apps import shared packages only through each package's public entry point. Apps never import from another app. Packages never import from apps. Enforced by lint.

**Example (baseline profile: Next.js / pnpm):**

```text
eslint: no-restricted-imports for "@acme/*/src/*" and "../../apps/*"
packages/ui/package.json "exports": { ".": "./src/index.ts" }
```

**How to verify:** Importing `apps/storefront` code from `apps/organizer-portal` fails lint.

**Level:** MUST  
**Triggered by:** FE01 ≠ "None"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### WEB-04 — Has strict TypeScript

**Requirement details:** Shared strict `tsconfig` for every app and package (`strict`, `noUncheckedIndexedAccess`, `noImplicitOverride`). Type check runs in CI with zero errors. No `any` without a lint-disable comment that gives a reason.

**Example (baseline profile: Next.js / pnpm):**

```text
packages/config/tsconfig.base.json → "strict": true, "noUncheckedIndexedAccess": true
pnpm -r typecheck   (tsc --noEmit)
```

**How to verify:** `pnpm -r typecheck` reports 0 errors; adding an implicit `any` fails it.

**Level:** MUST  
**Triggered by:** FE02 = "Next.js (React)" / "React + Vite" / "Angular"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### WEB-05 — Has lint and format checks

**Requirement details:** ESLint (Next.js core-web-vitals + typescript-eslint strict + jsx-a11y) and Prettier with shared configs. CI fails on any lint warning or unformatted file.

**Example (baseline profile: Next.js / pnpm):**

```text
pnpm -r lint -- --max-warnings 0
pnpm prettier --check .
```

**How to verify:** An unformatted file or a lint warning fails CI.

**Level:** MUST  
**Triggered by:** FE10 = "ESLint + Prettier"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### WEB-06 — Has typed, validated environment configuration

**Requirement details:** Each app validates its environment variables with a schema at build and server start, and fails fast with the variable's name. Server-only values are never prefixed `NEXT_PUBLIC_`. A committed `.env.example` documents every key; real `.env*.local` files are git-ignored.

**Example (baseline profile: Next.js / pnpm):**

```text
src/env.ts: z.object({ API_BASE_URL: z.string().url(), OIDC_CLIENT_SECRET: z.string().min(1) })
import "server-only" in modules that read secrets
```

**How to verify:** Removing a required variable stops `next build` / `next start` with a message naming it.

**Level:** MUST  
**Triggered by:** FE01 ≠ "None"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### WEB-07 — Has central dependency version management

**Requirement details:** Shared dependency versions defined once (pnpm catalog). Lockfile committed. CI installs with `--frozen-lockfile`.

**Example (baseline profile: Next.js / pnpm):**

```text
pnpm-workspace.yaml → catalog: { react: <ver>, next: <ver>, "@tanstack/react-query": <ver> }
apps/*/package.json → "next": "catalog:"
```

**How to verify:** No app or package pins its own version of a catalog dependency.

**Level:** SHOULD  
**Triggered by:** FE05 = "pnpm workspaces" / "pnpm + Turborepo"  
**Applies?:** Yes  
**Notes / evidence:** —

---

## 2. API integration

### WEB-08 — Has a generated, typed API client

**Requirement details:** `packages/api-client` is generated from the backend OpenAPI document (`/swagger/v1/swagger.json`). The generated output is committed, and CI regenerates it and fails on any difference. No hand-written request or response types for API calls.

**Example (baseline profile: Next.js / pnpm):**

```text
openapi-typescript ./openapi/v1.json -o src/schema.d.ts
openapi-fetch createClient<paths>({ baseUrl })
CI: pnpm api-client:generate && git diff --exit-code
```

**How to verify:** Changing a backend endpoint without regenerating the client fails CI.

**Level:** MUST  
**Triggered by:** FE06 = "Generated from the backend OpenAPI document"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### WEB-09 — Has envelope and ProblemDetails handling in one place

**Requirement details:** The API client unwraps `data` / `meta` once, in the client layer. Every non-2xx response becomes a typed `ApiError` carrying `status`, `title`, `detail`, field `errors`, `traceId` and `correlationId`. No component parses response envelopes itself.

**Example (baseline profile: Next.js / pnpm):**

```text
client.use({ onResponse }) → throw new ApiError(problemDetails)
const { items, page } = await events.list(...)   // already unwrapped
```

**How to verify:** Unit tests cover a 2xx list, a 2xx single item, a 400 with field errors and a 500, all through the shared client.

**Level:** MUST  
**Triggered by:** FE06 = "Generated from the backend OpenAPI document" AND API03 = "Standard envelope"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### WEB-10 — Has client-side server state with TanStack Query

**Requirement details:** One `QueryClient` per app with shared defaults (stale time, retry only on network or 5xx errors, never on 4xx). Query keys come from a key factory per resource, scoped by tenant and user. Mutations invalidate the affected keys. Components do not call `fetch` directly. Server Components may prefetch through the BFF and hydrate the query cache.

**Example (baseline profile: Next.js / pnpm):**

```text
eventKeys = { all: (t) => ["tenant", t, "events"], detail: (t, id) => [...eventKeys.all(t), id] }
useMutation({ mutationFn: updateEvent, onSuccess: () => qc.invalidateQueries({ queryKey: eventKeys.all(t) }) })
HydrationBoundary + dehydrate(queryClient) for SSR prefetch
```

**How to verify:** Lint rule bans `fetch(` in `apps/*/src/components`; a test shows that a mutation invalidates the list query; signing in as another tenant never shows cached data from the previous one.

**Level:** MUST  
**Triggered by:** FE13 = "TanStack Query (React Query)"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### WEB-11 — Has optimistic-concurrency handling in edit forms

**Requirement details:** Edit forms send the `version` they loaded. A 409 shows "This item was changed by someone else", reloads the latest data and keeps the user's unsaved input visible for comparison. No silent overwrite.

**Example (baseline profile: Next.js / pnpm):**

```text
onError: (e) => e.status === 409 && (toast.conflict(), qc.invalidateQueries(...))
```

**How to verify:** A Playwright test edits the same event in two browser contexts; the second save shows the conflict message and nothing is overwritten.

**Level:** MUST  
**Triggered by:** D07 = "Optimistic (row version / ETag)" AND FE01 includes "Organizer portal"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### WEB-12 — Has idempotent checkout

**Requirement details:** The storefront creates one `Idempotency-Key` per checkout attempt and reuses it on every retry of that attempt (double-click, network retry, page reload during payment). A new key is generated only for a new attempt.

**Example (baseline profile: Next.js / pnpm):**

```text
const key = useRef(crypto.randomUUID())   // stored in session for reloads
POST /api/v1/orders  Idempotency-Key: <key>
```

**How to verify:** A Playwright test double-submits checkout and retries after a forced network error; exactly one order exists.

**Level:** MUST  
**Triggered by:** API07.IDEM = "Yes" AND FE01 includes "Attendee storefront"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### WEB-13 — Has pagination matched to the API style

**Requirement details:** Admin tables in the organizer portal use offset paging (`page` / `pageSize`, showing the total). The storefront's public event feed and the check-in history use cursor paging (infinite scroll or "load more"). Page state lives in the URL so links and back navigation work.

**Example (baseline profile: Next.js / pnpm):**

```text
Portal: /events?page=2&pageSize=20&sort=-startsAt  → useQuery
Storefront: useInfiniteQuery({ getNextPageParam: (last) => last.meta.nextCursor })
```

**How to verify:** Tests cover page navigation with the URL updated, and cursor loading to the end of the feed.

**Level:** MUST  
**Triggered by:** API08 = "Both"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### WEB-14 — Has correlation IDs end to end

**Requirement details:** The BFF generates or forwards `X-Correlation-ID` on every API call and writes it in its own logs. Error screens and toasts show the correlation ID so users can quote it to support.

**Example (baseline profile: Next.js / pnpm):**

```text
headers: { "X-Correlation-ID": requestCorrelationId() }
<ErrorPanel reference={error.correlationId} />
```

**How to verify:** A test triggers an API error; the ID in the UI equals the one in the API logs.

**Level:** MUST  
**Triggered by:** O03 = "X-Correlation-ID"  
**Applies?:** Yes  
**Notes / evidence:** —

---

## 3. Security

### WEB-15 — Has backend-for-frontend authentication

**Requirement details:** The Next.js server runs the OIDC authorization-code flow (with PKCE) against the `I01` provider, stores tokens server-side or in an encrypted session, and refreshes them server-side. The browser receives only an `httpOnly; Secure; SameSite=Lax` session cookie. Access and refresh tokens are never sent to or readable by browser JavaScript, and never stored in local or session storage. Sign-out clears the session and calls the provider's end-session endpoint.

**Example (baseline profile: Next.js / pnpm):**

```text
/auth/login → provider → /auth/callback (server) → set-cookie: __Host-session=...; HttpOnly; Secure; SameSite=Lax
Route handlers proxy /bff/api/* → API with Authorization: Bearer <server-held token>
```

**How to verify:** Playwright checks `document.cookie` and web storage contain no token; the session cookie is `HttpOnly` and `Secure`.

**Level:** MUST  
**Triggered by:** FE07 = "Backend-for-frontend"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### WEB-16 — Has route protection and permission-aware UI

**Requirement details:** Next.js middleware redirects unauthenticated users away from protected routes. Navigation and actions are hidden or disabled based on the user's permissions (from the session). The API remains the authority, and a 403 from the API is shown as "not allowed", never as a crash.

**Example (baseline profile: Next.js / pnpm):**

```text
middleware.ts matcher: ["/(portal)/:path*"] → redirect("/auth/login")
<Can permission="events.write"><EditButton/></Can>
```

**How to verify:** Tests: anonymous user → login redirect; a user without `events.write` sees no edit action; a forced 403 shows the "not allowed" view.

**Level:** MUST  
**Triggered by:** I02 = "Permission / policy-based" AND FE01 includes "Organizer portal"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### WEB-17 — Has CSRF protection on BFF mutations

**Requirement details:** Every state-changing BFF route (POST, PUT, PATCH, DELETE) checks the `Origin` header against the app's own origin and requires a CSRF token or custom header in addition to the `SameSite` cookie.

**Example (baseline profile: Next.js / pnpm):**

```text
if (req.headers.get("origin") !== env.APP_ORIGIN) return 403
require header "x-csrf-token" matching the session value
```

**How to verify:** A cross-origin POST to a BFF route is rejected with 403.

**Level:** MUST  
**Triggered by:** FE07 = "Backend-for-frontend"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### WEB-18 — Has security headers

**Requirement details:** Content-Security-Policy with per-request nonces (no `unsafe-inline` scripts), `Strict-Transport-Security`, `X-Content-Type-Options: nosniff`, `Referrer-Policy: strict-origin-when-cross-origin`, `frame-ancestors 'none'`, and a `Permissions-Policy` that allows the camera only in the check-in app.

**Example (baseline profile: Next.js / pnpm):**

```text
middleware.ts sets CSP: script-src 'self' 'nonce-<n>' 'strict-dynamic'
Permissions-Policy: camera=(self)   (check-in)   camera=()   (others)
```

**How to verify:** An integration test asserts every header on a page response; an inline script without the nonce is blocked.

**Level:** MUST  
**Triggered by:** FE01 ≠ "None"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### WEB-19 — Has no secrets or personal data exposed client-side

**Requirement details:** The client bundle contains no secrets. Only intentionally public values use `NEXT_PUBLIC_`. Personal data (email, phone, payment details) is not written to client logs, analytics or error reports, and is not persisted in browser storage.

**Example (baseline profile: Next.js / pnpm):**

```text
CI: grep built .next/static for known secret patterns → fail
logger redact: ["email", "phone", "token"]
```

**How to verify:** The bundle scan finds no secrets; a test logs an object with an email and the output shows `***`.

**Level:** MUST  
**Triggered by:** SEC02 = "Personal data" / "Financial / regulated"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### WEB-20 — Has dependency & secret scanning

**Requirement details:** CI audits npm dependencies, and High or Critical findings fail the build. The existing secret scan covers `web/`. Dependabot covers the pnpm workspace.

**Example (baseline profile: Next.js / pnpm):**

```text
pnpm audit --audit-level high
gitleaks (repository-wide job)
dependabot.yml: package-ecosystem "npm", directory "/web"
```

**How to verify:** CI fails on a dependency with a known High vulnerability.

**Level:** MUST  
**Triggered by:** FE01 ≠ "None"  
**Applies?:** Yes  
**Notes / evidence:** —

---

## 4. UI & user experience

### WEB-21 — Has a shared UI kit

**Requirement details:** `packages/ui` holds the shadcn/ui-based primitives (button, input, dialog, table, form, toast) and the shared Tailwind preset and design tokens. Apps compose these and don't define their own primitives.

**Example (baseline profile: Next.js / pnpm):**

```text
import { Button, DataTable } from "@acme/ui"
packages/config/tailwind-preset.ts → colors, spacing, radius tokens
```

**How to verify:** No app contains its own copy of a primitive that exists in `@acme/ui` (review plus lint import rule).

**Level:** MUST  
**Triggered by:** FE08 = "shadcn/ui + Tailwind CSS"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### WEB-22 — Has WCAG 2.2 AA accessibility

**Requirement details:** Every app meets WCAG 2.2 AA: keyboard operable, visible focus, labelled form controls, sufficient contrast, announced errors. Automated axe checks run in Playwright on every main page, and serious or critical violations fail the build.

**Example (baseline profile: Next.js / pnpm):**

```text
const results = await new AxeBuilder({ page }).withTags(["wcag2a","wcag2aa","wcag22aa"]).analyze()
expect(results.violations.filter(v => ["serious","critical"].includes(v.impact!))).toEqual([])
```

**How to verify:** The axe suite passes; a deliberately unlabelled input fails it.

**Level:** MUST  
**Triggered by:** FE12 ≠ "None"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### WEB-23 — Has loading, empty and error states

**Requirement details:** Every data view has a loading state, an empty state and an error state with a retry. Each route segment has `error.tsx` and `not-found.tsx` boundaries. A 404 from the API shows the not-found page, not a generic error.

**Example (baseline profile: Next.js / pnpm):**

```text
app/(portal)/events/loading.tsx, error.tsx, not-found.tsx
if (e.status === 404) notFound()
```

**How to verify:** Component tests render each state; a Playwright test opens an unknown event ID and sees the not-found page.

**Level:** MUST  
**Triggered by:** FE01 ≠ "None"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### WEB-24 — Has forms with validation that matches the API

**Requirement details:** Forms validate on the client with schemas mirroring the API rules (required, lengths, end after start), for fast feedback. API 400 field `errors` are mapped onto the matching form fields. The API stays the final authority.

**Example (baseline profile: Next.js / pnpm):**

```text
react-hook-form + zodResolver(eventSchema)
onError: (e) => Object.entries(e.errors).forEach(([f, m]) => form.setError(f, { message: m[0] }))
```

**How to verify:** Tests: client validation blocks submit; a server-only rule (start in the past) shows its message on the right field.

**Level:** MUST  
**Triggered by:** FE01 ≠ "None"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### WEB-25 — Has consistent date, time and money display

**Requirement details:** The API returns UTC. The UI shows event times in the event's time zone once venues provide one (feature 003), and in the viewer's time zone until then, always with the zone shown. Prices are formatted with `Intl` using the order currency. One shared formatting module is used by every app.

**Example (baseline profile: Next.js / pnpm):**

```text
formatEventTime(utc, { timeZone: venue.timeZone ?? viewerZone })  → "1 Mar 2027, 19:00 (GMT+7)"
formatMoney(amount, currency)
```

**How to verify:** Unit tests cover zone conversion around a DST change and currency formatting.

**Level:** MUST  
**Triggered by:** FE01 ≠ "None"  
**Applies?:** Yes  
**Notes / evidence:** UI languages (localization) are not decided in configuration; English only until a configuration answer is added.

---

### WEB-26 — Has storefront performance budgets

**Requirement details:** Storefront pages meet Core Web Vitals "good" thresholds on a mid-range mobile profile: LCP < 2.5 s, INP < 200 ms, CLS < 0.1. JavaScript per route stays within a set budget. Images use `next/image`.

**Example (baseline profile: Next.js / pnpm):**

```text
Lighthouse CI on /, /events, /events/[id] with assertions for LCP, CLS, total JS bytes
```

**How to verify:** Lighthouse CI passes the budgets in the pipeline.

**Level:** SHOULD  
**Triggered by:** FE01 includes "Attendee storefront"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### WEB-27 — Has storefront SEO

**Requirement details:** Public event pages are server-rendered, with per-page title, description, canonical URL and Open Graph metadata, structured data (`schema.org/Event`), `sitemap.xml` and `robots.txt`. Private pages (checkout, my tickets) are `noindex`.

**Example (baseline profile: Next.js / pnpm):**

```text
export async function generateMetadata({ params }) { ... }
app/sitemap.ts, app/robots.ts
```

**How to verify:** A test fetches an event page without JavaScript and finds the title, metadata and `Event` JSON-LD.

**Level:** SHOULD  
**Triggered by:** FE01 includes "Attendee storefront" AND FE02 = "Next.js (React)"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### WEB-28 — Has an installable check-in PWA with camera scanning

**Requirement details:** The check-in app has a web app manifest and a service worker, is installable on Android and iOS, requests camera permission only when scanning starts, decodes QR codes on the device, and gives clear feedback (valid, already checked in, invalid, wrong event) within 1 second of a successful decode. Offline scanning is out of scope unless configuration changes.

**Example (baseline profile: Next.js / pnpm):**

```text
app/manifest.ts; service worker caches the app shell only
BarcodeDetector API with a JS decoder fallback
```

**How to verify:** Lighthouse "installable" passes; a Playwright test with a fake camera stream decodes a test QR code and shows the result.

**Level:** MUST  
**Triggered by:** FE04 = "Progressive web app"  
**Applies?:** Yes  
**Notes / evidence:** —

---

## 5. Observability

### WEB-29 — Has structured server logs and tracing for the BFF

**Requirement details:** The Next.js server logs JSON (timestamp, level, message, correlationId, traceId, app, environment, version) with personal data redacted. OpenTelemetry instruments incoming requests and outgoing API calls, and propagates `traceparent` to the API, so one trace spans browser request → BFF → API → database. The exporter is configured by settings.

**Example (baseline profile: Next.js / pnpm):**

```text
instrumentation.ts → registerOTel({ serviceName: "acme-storefront" })
pino logger with redact paths
```

**How to verify:** One storefront page load shows a trace containing the BFF span and the API's spans.

**Level:** MUST  
**Triggered by:** O02 = "OpenTelemetry"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### WEB-30 — Has client error reporting

**Requirement details:** Unhandled client errors and failed API calls are reported to the BFF (which logs them with the correlation ID), with no personal data. A global error boundary shows a friendly message with the reference ID.

**Example (baseline profile: Next.js / pnpm):**

```text
app/global-error.tsx → POST /bff/client-errors { message, route, correlationId }
```

**How to verify:** A thrown test error in a component produces one server log entry with the route and correlation ID.

**Level:** SHOULD  
**Triggered by:** FE01 ≠ "None"  
**Applies?:** Yes  
**Notes / evidence:** A third-party error-monitoring service is not decided in configuration.

---

### WEB-31 — Has health endpoints for each app

**Requirement details:** Each app exposes a liveness endpoint (process up) and a readiness endpoint (can reach the API and the OIDC provider), for container orchestration.

**Example (baseline profile: Next.js / pnpm):**

```text
app/health/live/route.ts → 200
app/health/ready/route.ts → 200 | 503
```

**How to verify:** With the API stopped, readiness returns 503 and liveness returns 200.

**Level:** MUST  
**Triggered by:** FE11 = "Container image (Next.js standalone output)"  
**Applies?:** Yes  
**Notes / evidence:** —

---

## 6. Testing

### WEB-32 — Has unit and component tests with API mocking

**Requirement details:** Vitest + Testing Library for components, hooks and shared packages. The API is mocked at the network level (MSW) using the generated types, never by mocking the client module.

**Example (baseline profile: Next.js / pnpm):**

```text
http.get("*/api/v1/events", () => HttpResponse.json({ data: [...], meta: {...} }))
render(<EventsTable/>, { wrapper: QueryProvider }); expect(await screen.findByText("Spring Jazz Night"))
```

**How to verify:** `pnpm -r test` runs green in CI.

**Level:** MUST  
**Triggered by:** FE09 = "Vitest + Testing Library + Playwright"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### WEB-33 — Has a coverage report and threshold

**Requirement details:** Coverage is collected on every run and published as a CI artifact. Line coverage on `web/packages/*` is at least 80 % (mirrors `T05`). App coverage is reported without a threshold.

**Example (baseline profile: Next.js / pnpm):**

```text
vitest --coverage (v8) with thresholds { lines: 80 } in packages/*/vitest.config.ts
```

**How to verify:** The coverage report is available after each CI run, and dropping below 80 % in a package fails CI.

**Level:** MUST  
**Triggered by:** T05 = "Coverage report + minimum threshold"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### WEB-34 — Has end-to-end tests for critical journeys

**Requirement details:** Playwright runs against the real API (Docker Compose + seeded data) and a test OIDC provider. Journeys: organizer signs in and creates, edits and deletes an event; attendee browses, buys a ticket and sees its QR code; door staff scans a ticket and sees it checked in.

**Example (baseline profile: Next.js / pnpm):**

```text
docker compose --profile e2e up -d   (api, postgres, oidc-mock)
pnpm --filter e2e test
```

**How to verify:** The end-to-end suite passes in CI for every journey of the apps that exist.

**Level:** MUST  
**Triggered by:** FE09 = "Vitest + Testing Library + Playwright"  
**Applies?:** Yes  
**Notes / evidence:** Journeys are added as each app is built (008 portal, 009 storefront, 010 check-in).

---

## 7. Build & delivery

### WEB-35 — Has a frontend CI pipeline

**Requirement details:** Frontend jobs run in the same workflow as the backend, path-filtered to `web/**` and the OpenAPI document: frozen install → format → lint → typecheck → API client drift check → unit tests with coverage → build → end-to-end tests. Any failure fails the pipeline.

**Example (baseline profile: Next.js / pnpm):**

```text
.github/workflows/ci.yml: job web (paths: web/**, backend/src/Acme.Ticketing.Api/**)
```

**How to verify:** A change under `web/` triggers the frontend jobs; a lint warning fails them.

**Level:** MUST  
**Triggered by:** FE03 = "Same repository (`web/` folder)"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### WEB-36 — Has a container image per app after a successful build

**Requirement details:** Each app gets a multi-stage Dockerfile from Next.js `output: "standalone"`: minimal pinned Node base, non-root user, no secrets (runtime env only), `.dockerignore`, tagged with the commit SHA. It is built only after the frontend lint and test jobs pass.

**Example (baseline profile: Next.js / pnpm):**

```text
FROM node:<LTS>-alpine AS build ... pnpm --filter storefront build
FROM gcr.io/distroless/nodejs<LTS> ; USER nonroot ; CMD ["apps/storefront/server.js"]
docker build -t acme-storefront:${GITHUB_SHA} (needs: web)
```

**How to verify:** CI produces a tagged image per app; each container runs as non-root.

**Level:** MUST  
**Triggered by:** FE11 = "Container image (Next.js standalone output)"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### WEB-37 — Has a reproducible local frontend environment

**Requirement details:** With the backend running locally (backend `DEL-01`), one command starts any app in dev mode against the local API, with a local test OIDC provider available through a Docker Compose profile. `web/README.md` covers prerequisites, run, test, configuration and structure.

**Example (baseline profile: Next.js / pnpm):**

```text
docker compose --profile web up -d   (postgres, api, oidc-mock)
pnpm --filter organizer-portal dev
```

**How to verify:** A new developer runs an app against the local API using only the READMEs.

**Level:** MUST  
**Triggered by:** FE01 ≠ "None"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### WEB-38 — Has frontend items in the compliance report

**Requirement details:** `docs/compliance-report.md` lists every `WEB-` item with `Applies?: Yes`, with its result, implementing files and covering tests, updated as items are completed (extends `OPS-04`).

**Example (baseline profile: Next.js / pnpm):**

```text
| WEB-15 | Done | web/apps/storefront/src/app/auth/callback/route.ts | e2e/auth.spec.ts |
```

**How to verify:** The report covers every `WEB-` item with `Applies?` = Yes.

**Level:** MUST  
**Triggered by:** FE01 ≠ "None"  
**Applies?:** Yes  
**Notes / evidence:** —

---

## Scheduling

**Status (2026-12-07): deferred.** None of features 008–010 is started and no `WEB-` item is implemented. Reasons: this checklist is still a draft pending review; the frontend is a separate stack (Next.js) from the backend work, which is complete through feature 012; and the contracts the apps use are stable and documented (`/api/v1`, and the live-update hub in `docs/live-updates.md`). The work continues in a later session, starting with the review of this checklist; nothing in the backend is blocked by it.

| Feature | Items delivered |
|---|---|
| 008 Frontend foundation + organizer portal | WEB-01 to WEB-11, WEB-13 (offset), WEB-14 to WEB-25, WEB-29 to WEB-38 (each for the portal) |
| 009 Attendee storefront | WEB-12, WEB-13 (cursor), WEB-26, WEB-27; WEB-15, WEB-18, WEB-22, WEB-23, WEB-29, WEB-31, WEB-34, WEB-36 extended to the storefront |
| 010 Door check-in app | WEB-28; WEB-15, WEB-18, WEB-22, WEB-23, WEB-29, WEB-31, WEB-34, WEB-36 extended to check-in |

All 38 items have `Applies?: Yes` under the current Effective Answers. When an `FE` answer changes,
re-check the `Triggered by` condition of every item that references it.
