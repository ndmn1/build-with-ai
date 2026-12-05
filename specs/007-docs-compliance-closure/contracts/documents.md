# Contract: Document outlines

Required headings and content rules for each document this feature creates or edits. A task is done when
its document has every heading and every rule holds. Links are relative; code is referenced by path,
not copied.

## `README.md` (edited, `DEL-05`)

Required sections, in this order: Prerequisites · Getting started (run locally) · Local credentials ·
Build, test and checks · Logs and traces · Configuration · Project structure · Commit messages.
Rules:
- Every setting the service reads is a row exactly once with default, rules and secret flag (SC-002).
- Project structure matches `backend/src`, `backend/tests`, `docs/`, `.github/` on disk.
- Links to `docs/operations/secrets.md`, `docs/integrations.md` and `docs/compliance-report.md` exist.
- Steps are runnable from a fresh clone (FR-011).

## `docs/architecture.md` (edited, `DEL-05`)

- One diagram of the whole system: layers and dependency direction, request path (middleware order),
  PostgreSQL, the in-process jobs and their lease, the external payment provider, and the Phase 2 seams
  drawn as dashed boxes. Text diagram (Mermaid or ASCII) so it renders on GitHub and diffs.
- A "Key decisions" list linking every ADR 0001–0023 with a one-line reason.
- "Phase 2 seams" keeps its prose and links to `docs/integrations.md` for the table.
- Statements overtaken by features 002–006 are corrected (FR-015).

## `docs/adr/README.md` (edited)

- Intro lists research of features 001–006 and their ID ranges (`R1` … `R96`).
- One row per ADR file; none missing, none pointing at a missing file.

## `docs/operations/secrets.md` (new, `SEC-04`)

Headings: What counts as a secret · The secrets (table, one row per secret setting) · How a deployed
environment supplies them · Rotating a secret · What the service does when one is wrong · Evidence that no
secret is stored · What is verified now and what waits for a deployed environment.
Rules:
- Table rows equal the README's secret-flagged settings, no more, no fewer (SC-007).
- "What the service does" lists only existing startup checks, each with its test class, and states that a
  placeholder value is not detected (FR-033, R103).
- "Evidence" links to the report's evidence table (history scan, image scan, settings-file check) and says
  the pipeline does not yet scan the image (R100).
- States that `.env` and `.env.example` are local-only and that no `appsettings.Staging/Production.json`
  exists (R101).
- Names AWS Secrets Manager as the target store and states the contract for any store (R102).
- No secret value, not even an example-looking one, appears in the file.

## `docs/integrations.md` (new, `INT-08`)

Headings: The rule · The pattern, worked through the payment gateway · The five deferred integrations
(table plus one short subsection each) · What stays unchanged · Checks that keep the rule true · What is
not yet guarded.
Rules:
- Each integration row carries the fields of the "Integration seam" record in `data-model.md`.
- Interface names not yet in code are labelled "to add (proposal)".
- "Checks" names the existing architecture tests and says no test yet names cloud libraries (R104).
- The worked example links only to paths that exist (R105).

## `backend-scaffold-checklist.md` (edited)

Only the `Notes / evidence` line of `DEL-05`, `OPS-04`, `SEC-04`, `INT-08` changes, each to
`See [docs/compliance-report.md](docs/compliance-report.md) — <ID> row`. Nothing else in the file changes.
