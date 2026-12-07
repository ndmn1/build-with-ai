# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this repository is

A project for building software effectively with AI, using Spec Kit (spec-driven development). The product is **Acme.Ticketing**: a multi-tenant event ticketing SaaS (MVP stage). Organizers (tenants) create events, venues and ticket types and sell tickets; attendees buy tickets; door staff check attendees in.

The repository holds the backend API (C# / ASP.NET Core, in `backend/`: `backend/src` and `backend/tests`) and, from feature 008, three Next.js frontend apps in `web/` (`FE01`–`FE03`): an organizer portal, an attendee storefront and a door check-in app.

Feature 001 created the solution `Acme.Ticketing.slnx` (.NET 10, SDK pinned in `global.json`). Its .NET files (`Acme.Ticketing.slnx`, `global.json`, `Directory.*.props`, `.config/`, `Dockerfile`) are in `backend/`. Run .NET commands from `backend/` (Docker must be running for integration tests):

```bash
dotnet restore --locked-mode                         # lock files are committed; never update them by accident
dotnet format --verify-no-changes                    # format/style check (CI fails on any change)
dotnet build -c Release                              # warnings are errors: must be 0 warnings
dotnet test -c Release --filter "Category!=Performance" --collect:"XPlat Code Coverage" --results-directory TestResults
dotnet test tests/Acme.Ticketing.IntegrationTests -c Release --filter "FullyQualifiedName~ListEventsTests"   # one test class
dotnet test tests/Acme.Ticketing.IntegrationTests -c Release --filter "Category=Performance"                 # SC-005, local only
ACME_TEST_MESSAGING=memory|rabbit|unreachable dotnet test tests/Acme.Ticketing.IntegrationTests -c Release --filter "Category!=Performance"   # events switch modes (also ACME_TEST_CACHE=redis|unreachable)
dotnet tool restore                                  # dotnet-ef and reportgenerator
dotnet reportgenerator -reports:"TestResults/**/coverage.cobertura.xml" -targetdir:coverage-report -reporttypes:"Html;JsonSummary" -assemblyfilters:"+Acme.Ticketing.Domain;+Acme.Ticketing.Application"   # gate: 80 % lines
dotnet ef migrations add <Name> --project src/Acme.Ticketing.Infrastructure --startup-project src/Acme.Ticketing.Api --output-dir Persistence/Migrations
dotnet ef migrations has-pending-model-changes --project src/Acme.Ticketing.Infrastructure --startup-project src/Acme.Ticketing.Api
docker compose up -d                                 # from the repository root: PostgreSQL and Redis; needs .env from .env.example
```

Integration tests share one PostgreSQL container and run serially; tests that need other settings or an environment create their own `ApiFactory`. `dotnet ef migrations bundle` adds your runtime to the lock files: discard that change. README.md has setup, configuration and conventions; docs/architecture.md and docs/adr/ explain the design.

## Sources of truth

| File | Role |
|---|---|
| [configuration.md](configuration.md) | The decisions. Use the **Effective Answer** column, never `Default` or `Your Answer` alone. |
| [backend-scaffold-checklist.md](backend-scaffold-checklist.md) | The 65 backend requirements, each with a Level, a `Triggered by` condition (referring to configuration IDs) and an `Applies?` status. |
| [frontend-scaffold-checklist.md](frontend-scaffold-checklist.md) | The 38 frontend requirements (`WEB-01`–`WEB-38`) in the same format, triggered by the `FE` configuration answers. Draft until reviewed. |
| [.specify/memory/constitution.md](.specify/memory/constitution.md) | Binding project rules, derived from the three files above. Every Spec Kit command must comply. |
| `specs/NNN-<feature>/` | Per-feature `spec.md`, `plan.md`, `tasks.md`, created by Spec Kit. |

If these disagree, configuration.md and the checklists win. Stop and tell the user, then amend the constitution with `/speckit-constitution`; don't silently pick one. When a configuration answer changes, update its Effective Answer and re-check the `Triggered by` condition of every checklist item that references it.

## Scope

- Backend checklist `Applies?: Yes` (58 items) is **Phase 1** plus the four items promoted from Phase 2 on 2026-12-05 (INT-04 in feature 011, built; INT-02, INT-06 and INT-07 in feature 012, built, their compliance rows are closed by the last tasks of feature 012): build and verify these. The count stays 58 because the promotion already raised it from 54.
- `Applies?: Deferred (Phase 2)`: INT-05 object storage and SEC-03 service-to-service auth. Don't implement them yet, but design so each can be added later behind an application interface without reworking existing code. Their configuration answers (MinIO, client credentials) are already decided.
- `Applies?: Deferred (Phase 3)`: TST-06, OPS-01 to OPS-03. These need a deployed environment; the OPS items may be delivered as docs only.
- `API-16` is `No`, because the API is code-first (`API09`).
- An item is done only when its **How to verify** step passes. `OPS-04` requires `docs/compliance-report.md` to list every `Yes` item with result, implementing files and covering tests. Update it as items are completed.
- Checklist **Example** blocks use the C# / ASP.NET Core baseline, which is the chosen stack.
- **Frontend (`FE01`–`FE13`)** is in scope after backend feature 007. Its requirements are the `WEB-` items in [frontend-scaffold-checklist.md](frontend-scaffold-checklist.md), delivered in features 008–010 per that file's Scheduling table. Frontend apps use only the public `/api/v1` contract and never reach the database or backend internals. `docs/compliance-report.md` also lists the `WEB-` items once 008 starts. **Status (2026-12-07): deferred.** Features 008–010 are not started; they continue in a later session, once `frontend-scaffold-checklist.md` has been reviewed. The backend (001–012) does not wait for them: the API contract and the live-update hub contract (`docs/live-updates.md`) they will use are stable.

## Workflow (Spec Kit)

Build one feature at a time through the full cycle:

`/speckit-constitution` (once, or to amend) → `/speckit-specify` → `/speckit-clarify` → `/speckit-plan` → `/speckit-checklist` (optional) → `/speckit-tasks` → `/speckit-analyze` → `/speckit-implement` → `/speckit-converge` (repeat implement and converge until converged)

- `spec.md` describes what and why, with no tech stack. Technical choices belong in `plan.md` and come from the Effective Answers.
- The user reviews each generated artifact before the next step. Commit once the work makes a meaningful commit; small follow-ups wait and go into the next one (see "Commit messages").
- In a new session, `/next` ([.claude/skills/next/SKILL.md](.claude/skills/next/SKILL.md)) reports the current feature, its stage and the next command.

Planned features:

| Feature | Scope |
|---|---|
| 001 | Foundation + Events CRUD; API docs page, security headers and request limits, trace export, CI pipeline, container image |
| 002 | Multi-tenancy, auth, audit trail; rate limiting, CORS |
| 003 | Venues + ticket types |
| 004 | Orders: idempotent purchase, seat concurrency, payment sandbox |
| 005 | Background workers |
| 006 | Check-in |
| 007 | Docs, compliance report |
| 008 | Frontend foundation + organizer portal: `web/` workspace, shared UI kit and generated API client, sign-in (backend-for-frontend), events, venues and ticket types management |
| 009 | Attendee storefront: public event browsing, ticket purchase, my tickets (QR codes) |
| 010 | Door check-in app: installable web app, camera QR scanning, check-in |
| 011 | Redis read cache for venues, events and ticket types (INT-04); off by default |
| 012 | Domain events with an outbox and RabbitMQ (INT-02), email and SMS notifications (INT-06), live updates over SignalR with a Redis backplane (INT-07), the `ticketing-ops` tool for dead events (`backend/src/Acme.Ticketing.Operations`) |

Phase 2 items that remain (INT-05, SEC-03) are added after 007; features 011 and 012 were promoted ahead of them. Frontend features 008–010 also follow 007 and are deferred (status 2026-12-07: not started, to continue in a later session); the order between them and Phase 2 is decided when that session starts.

## Cross-cutting rules that span many files

- **Clean Architecture (`A01`, `CB-02`, `TST-05`).** Dependencies point inward: Api → Application → Domain, and Infrastructure → Application, Domain. Domain references no framework or database package. Architecture tests enforce this.
- **One composition root (`CB-03`).** Each layer exposes a single `Add<Layer>()` method, and `Program.cs` only calls those methods.
- **Tenant isolation (`I04`, `SEC-06`).** The tenant comes from a validated token claim, never a client header. Every query (EF global filter on `TenantId`), cache key, file path and background job is tenant-scoped.
- **Audit trail (`SEC-07`).** Append-only audit rows are written in the same transaction as the change.
- **API contract.** Every success response uses the `data + meta` envelope (`API-05`). Every error uses ProblemDetails from one central handler (`API-06`, `API-07`). URLs are `/api/v1/...` and kebab-case.

## Commit messages

Format:

```
<type>: <summary>
- <detail 1>
- <detail 2>
```

`<type>` is one of `feat`, `fix`, `docs`, `refactor`, `test`, `build`, `ci`, `chore`, `perf`, `style`. The summary is lowercase, imperative and has no trailing period. Example:

```
docs: add speckit constitution
- derive principles from phase 1 checklist items
- mark phase 2 and 3 items as deferred
```

Commit by size, not by step. A commit holds a meaningful unit of work: a new or revised artifact (`spec.md`, `plan.md`, `tasks.md`, the constitution), or implemented tasks with their code, tests, doc and compliance-report updates and their `[X]` ticks.

- When a step only produces a small change, don't commit it yet: leave it uncommitted and include it in the next commit. Small changes include a converge run that appends one or two tasks, an implement run that fixes a line or a count and ticks a task, or a single table row.
- Convergence tasks and the implement run that completes them go in one commit, with a message that names the task IDs.
- Split a commit only when its parts are unrelated (for example a fix and an unrelated docs change).

[.githooks/commit-msg](.githooks/commit-msg) enforces this format, and git trailers like `Co-Authored-By:` are allowed. After a fresh clone, enable it with `git config core.hooksPath .githooks`.

## Editing the spec documents

Keep IDs stable (`P01`, `API07.IDEM`, `SEC-06`, …). Checklist triggers, the constitution and the compliance report all refer to them.
