# AI usage and how to regenerate

This repository was produced with Claude Code and Spec Kit (spec-driven development). This page lists what was given to the AI,
where each input lives, and the steps to run the same process again. What was built and how to run it is in the
[README](../README.md); the design is in [architecture.md](architecture.md) and [adr/](adr/).

## Scope of the submission

| Area | Status |
|---|---|
| Backend, features 001 to 007 and 011, 012 | Built and verified: 58 Phase 1 checklist items pass ([compliance-report.md](compliance-report.md)) |
| Frontend, features 008 to 010 (organizer portal, storefront, door app) | **Not built.** Deferred to a later session until [frontend-scaffold-checklist.md](../frontend-scaffold-checklist.md) is reviewed. The API contract they would use is stable |
| INT-05 object storage, SEC-03 service-to-service auth | Deferred (Phase 2); designed behind application interfaces |
| TST-06, OPS-01 to OPS-03 | Deferred (Phase 3); need a deployed environment |

## AI inputs

### 1. Decisions written by a person (the specification of the project)

| File | What it is |
|---|---|
| [configuration.md](../configuration.md) | Every project decision with its *Effective Answer* (language, architecture, security, data, integrations, delivery) |
| [backend-scaffold-checklist.md](../backend-scaffold-checklist.md) | 65 backend requirements, each with a level, a trigger and an `Applies?` status |
| [frontend-scaffold-checklist.md](../frontend-scaffold-checklist.md) | 38 frontend requirements (draft) |
| [.specify/memory/constitution.md](../.specify/memory/constitution.md) | Binding project rules derived from the three files above (amended to v1.2.0) |

### 2. Rules and skills given to the agent

| File | Role |
|---|---|
| [CLAUDE.md](../CLAUDE.md) | Standing rules: sources of truth, scope, workflow, architecture rules, commit format |
| `.claude/skills/speckit-*/SKILL.md` | The Spec Kit commands: constitution, specify, clarify, plan, checklist, tasks, analyze, implement, converge |
| [.claude/skills/next/SKILL.md](../.claude/skills/next/SKILL.md) | Reports the current feature, its stage and the next command |
| `.claude/settings.json` | Agent settings |
| `.specify/templates/`, `.specify/scripts/`, `.specify/workflows/` | Spec Kit templates and helper scripts (Spec Kit 1.4.5, see `.specify/integrations/*.manifest.json`) |
| [.githooks/commit-msg](../.githooks/commit-msg) | Enforces the commit message format |

### 3. Prompts

One feature description was given to `/speckit-specify` per feature. The exact text is on the `**Input**` line (line 9) of each
`specs/NNN-*/spec.md`. Later steps (`clarify`, `plan`, `tasks`, `analyze`, `implement`, `converge`) were run without extra text,
so the skills read the artifacts of the feature; the answers given to clarification questions are recorded (in 8 of 9 features) in the `## Clarifications`
section of each `spec.md`.

| Feature | Prompt to `/speckit-specify` |
|---|---|
| 001 | Foundation + Events CRUD: layered structure, composition roots, health checks, logging, central error handling, response envelope, versioned kebab-case routes, local containers; Events with create, read, update, delete and paged list; organizer-owned, soft-deleted, audit columns, optimistic concurrency; everything else out of scope. Full text: [spec.md](../specs/001-foundation-events-crud/spec.md) |
| 002 | "Feature 002: multi-tenancy, authentication and authorization, and an append-only audit trail, plus rate limiting and CORS" |
| 003 | "Feature 003: venues and ticket types" (planned in CLAUDE.md; no further description) |
| 004 | "Orders: idempotent ticket purchase, seat concurrency, payment sandbox" |
| 005 | "005 Background workers" |
| 006 | "Check-in: door staff validate attendee tickets by QR code at an event, with tenant-scoped, audited, idempotent check-in and duplicate-scan handling." |
| 007 | "close DEL-05, OPS-04, SEC-04, INT-08; docs only" |
| 011 | "Redis cache for INT-04: cache the venue, ticket type and event reads behind an application interface, with tenant-scoped keys, invalidation on every write, and a fallback to the database when the cache is unavailable" |
| 012 | Messaging, notifications and real-time updates: reliable domain events, email and SMS notifications per organizer, live updates per organizer, all off by default (INT-02, INT-06, INT-07). Full text: [spec.md](../specs/012-messaging-notifications-realtime/spec.md) |

### 4. What the AI produced (kept as evidence of the process)

`specs/NNN-*/` holds, for each feature: `spec.md`, `plan.md`, `research.md`, `data-model.md`, `contracts/`, `quickstart.md`,
`tasks.md` (every task ticked when done) and, where recorded, measured results (for example
[012 gate-results.md](../specs/012-messaging-notifications-realtime/gate-results.md)). Design decisions are in [adr/](adr/).
The git history follows the commit format in CLAUDE.md, so each commit message lists what its feature added.

## Steps to regenerate

Prerequisites: [Claude Code](https://claude.com/claude-code), the .NET SDK pinned in `backend/global.json`, Docker, Git.
The Spec Kit files are already in the repository, so `specify init` is not needed.

1. Clone the repository and enable the commit hook: `git config core.hooksPath .githooks`.
2. Start from the inputs only. The commit [`5fdcca4`](https://github.com/ndmn1/build-with-ai/commit/5fdcca4) has the configuration,
   the checklists, CLAUDE.md and the skills and nothing generated. Check it out on a new branch
   (`git switch -c regenerate 5fdcca4`), or delete `backend/`, `specs/`, `docs/` and `.specify/memory/constitution.md`.
3. Open Claude Code in the repository root. If `.specify/memory/constitution.md` is absent, run `/speckit-constitution`
   (it derives the rules from the configuration and the two checklists).
4. For each feature in order (001 to 007, then 011, 012), run the cycle below, pasting the prompt from the table above
   into the first command, and review each generated artifact before the next step:

   ```
   /speckit-specify <prompt>  ->  /speckit-clarify  ->  /speckit-plan  ->  /speckit-tasks
   ->  /speckit-analyze  ->  /speckit-implement  ->  /speckit-converge   (repeat implement and converge until converged)
   ```

   `/next` reports where you are. `/speckit-checklist` is optional.
5. From `backend/` check the result: `dotnet restore --locked-mode`, `dotnet format --verify-no-changes`,
   `dotnet build -c Release` (0 warnings), then `dotnet test -c Release --filter "Category!=Performance"` with Docker running.
   The README lists the switch modes for messaging and cache.
6. Run the service as the README describes (`docker compose up -d`, user secrets, `dotnet run`).

Notes: a model is not deterministic, so a regenerated codebase will differ in details while meeting the same specs and tests.
The clarification answers and review decisions made along the way are part of the input; they are recorded in each `spec.md`
and in the ADRs, so reuse them rather than answering again. The pinned package versions and lock files in `backend/` are
committed so a restore gives the same dependencies.
