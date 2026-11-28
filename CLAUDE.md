# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this repository is

There is no application code yet. The repo holds two specification documents that drive an AI-generated backend scaffold:

- [configuration.md](configuration.md) is a questionnaire of project decisions, grouped by area (Project, Language & Runtime, Architecture, API, Data, Identity, Background Work, Observability, Testing, Delivery, Security). Each row has a stable ID (`P01`, `L03`, `API07.IDEM`, `D04`, `T04.ARCH`, `SEC04`, …) and the columns `Default`, `Your Answer`, `Effective Answer`, `Notes` and `Priority`.
- [backend-scaffold-checklist.md](backend-scaffold-checklist.md) lists 65 requirements (`CB-*`, `API-*`, `SEC-*`, `DAT-*`, `INT-*`, `OBS-*`, `TST-*`, `DEL-*`, `OPS-*`). Each item has a Requirement, an Example (written for the baseline C# / ASP.NET Core profile), How to verify, a Level (MUST/SHOULD), a `Triggered by` condition, an `Applies?` status and `Notes / evidence`.

The likely next step is to scaffold a backend project in this repo from these two files. Build, lint and test commands do not exist until that scaffold is created.

## How the two documents connect

1. **Effective Answer** is the value to scaffold with. It is `Your Answer` when one is filled in, otherwise `Default`. Do not scaffold until every `Required` row with no default is answered (`P01`, `P02`, `P03`, `A02`, `SEC02`). Ask the user for these values instead of inventing them.
2. **`Triggered by`** on a checklist item refers to configuration IDs, for example `API07.RATE = Yes`, `B02 ≠ "None"` or `P03 ≠ "Prototype / proof of concept"`. Evaluate each condition against the Effective Answers to decide `Applies?` (Yes / No). Re-evaluate whenever an answer changes, because the `Applies?` values now in the checklist were computed from the defaults. The `OPS-*` items are `Pending` until `P03` (project stage) is answered.
3. The **Example** blocks show the C# / .NET baseline. When `L01`–`L03` pick another stack, carry each requirement over to that stack's equivalent tools (the configuration options list them, e.g. JUnit 5 / Mockito, Jest / Vitest, pytest, gofmt / golangci-lint) rather than copying .NET code.
4. Every applicable item is satisfied only when its **How to verify** step passes. `OPS-04` requires a `docs/compliance-report.md` that lists every item with `Applies? = Yes`, with result, implementing files and covering tests. Keep that report current as items are implemented.

## Baseline profile (Effective Answers when nothing is overridden)

C# / .NET (current LTS) with ASP.NET Core Web API and strict compiler settings (nullable, warnings as errors). Layered architecture, Mapperly-style source-generated mapping. REST with `/api/v1` URL versioning, code-first OpenAPI + Swagger UI, kebab-case URLs, `data + meta` success envelope, ProblemDetails (RFC 9457) errors, FluentValidation, offset pagination, filtering and sorting, idempotency keys, rate limiting, CORS. Provider-neutral EF Core (PostgreSQL by default) with ORM migrations, UUID v7 IDs, hard delete, CreatedAt/By + UpdatedAt/By audit columns, optimistic concurrency. Pluggable JWT/OIDC authentication with policy-based authorization, single tenant. In-process hosted-service worker, a sample HTTP client integration, AWS-compatible cloud services behind interfaces. Serilog, OpenTelemetry, `X-Correlation-ID`, liveness and readiness health checks. xUnit + NSubstitute + Testcontainers, coverage report, `dotnet format`, Roslyn analyzers. Docker Compose for local development, user secrets + git-ignored `.env`, multi-stage Dockerfile, AWS Secrets Manager when deployed.

Structural expectations from the checklist that span many files:
- `CB-02`: dependency direction is Api → Application → Domain, and Infrastructure → Application, Domain. Domain references no framework or database packages. Tests live in `tests/<Name>.UnitTests` and `tests/<Name>.IntegrationTests`.
- `CB-03`: one composition root. Each layer exposes a single `Add<Layer>()` registration method, and `Program.cs` only calls those methods.
- `CB-01` / `DEL-05`: a fresh clone must build and run with the README commands. The README must cover prerequisites, run, test, configuration and project structure, and `docs/architecture.md` must exist with ADRs under `docs/adr/`.

## Editing the spec documents

- Keep the IDs stable. Checklist triggers and the compliance report refer to them.
