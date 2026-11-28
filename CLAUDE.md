# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this repository is

A project for building software effectively with AI, using Spec Kit (spec-driven development). The product is **Acme.Ticketing**: a multi-tenant event ticketing SaaS (MVP stage). Organizers (tenants) create events, venues and ticket types and sell tickets; attendees buy tickets; door staff check attendees in.

There is no application code yet. Build, lint and test commands will be added here once feature 001 creates the solution.

## Sources of truth

| File | Role |
|---|---|
| [configuration.md](configuration.md) | The decisions. Use the **Effective Answer** column, never `Default` or `Your Answer` alone. |
| [backend-scaffold-checklist.md](backend-scaffold-checklist.md) | The 65 requirements, each with a Level, a `Triggered by` condition (referring to configuration IDs) and an `Applies?` status. |
| [.specify/memory/constitution.md](.specify/memory/constitution.md) | Binding project rules, derived from the two files above. Every Spec Kit command must comply. |
| `specs/NNN-<feature>/` | Per-feature `spec.md`, `plan.md`, `tasks.md`, created by Spec Kit. |

If these disagree, configuration.md and the checklist win. Stop and tell the user, then amend the constitution with `/speckit-constitution`; don't silently pick one. When a configuration answer changes, update its Effective Answer and re-check the `Triggered by` condition of every checklist item that references it.

## Scope

- `Applies?: Yes` (54 items) is **Phase 1**: build and verify these.
- `Applies?: Deferred (Phase 2)`: INT-02 queue, INT-04 cache, INT-05 object storage, INT-06 notifications, INT-07 real-time, SEC-03 service-to-service auth. Don't implement them yet, but design so each can be added later behind an application interface without reworking existing code. Their configuration answers (RabbitMQ, Redis, MinIO, Email + SMS, SignalR, client credentials) are already decided.
- `Applies?: Deferred (Phase 3)`: TST-06, OPS-01 to OPS-03. These need a deployed environment; the OPS items may be delivered as docs only.
- `API-16` is `No`, because the API is code-first (`API09`).
- An item is done only when its **How to verify** step passes. `OPS-04` requires `docs/compliance-report.md` to list every `Yes` item with result, implementing files and covering tests. Update it as items are completed.
- Checklist **Example** blocks use the C# / ASP.NET Core baseline, which is the chosen stack.

## Workflow (Spec Kit)

Build one feature at a time through the full cycle:

`/speckit-constitution` (once, or to amend) → `/speckit-specify` → `/speckit-clarify` → `/speckit-plan` → `/speckit-checklist` (optional) → `/speckit-tasks` → `/speckit-analyze` → `/speckit-implement` → `/speckit-converge` (repeat implement and converge until converged)

- `spec.md` describes what and why, with no tech stack. Technical choices belong in `plan.md` and come from the Effective Answers.
- The user reviews each generated artifact before the next step. Commit after each step.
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

Phase 2 items are added after 007.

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

[.githooks/commit-msg](.githooks/commit-msg) enforces this format, and git trailers like `Co-Authored-By:` are allowed. After a fresh clone, enable it with `git config core.hooksPath .githooks`.

## Editing the spec documents

Keep IDs stable (`P01`, `API07.IDEM`, `SEC-06`, …). Checklist triggers, the constitution and the compliance report all refer to them.
