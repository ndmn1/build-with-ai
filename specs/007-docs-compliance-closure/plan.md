# Implementation Plan: Documentation and Compliance Closure

**Branch**: `007-docs-compliance-closure` | **Date**: 2026-12-05 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `specs/007-docs-compliance-closure/spec.md`

## Summary

Close `DEL-05`, `OPS-04`, `SEC-04` and `INT-08` by changing documentation only (FR-001). No file under
`backend/` changes. The work is four deliverables and one verification pass:

1. **README and architecture reconciled against the code (`DEL-05`, R97–R99).** The configuration
   table is compared with the options classes and `appsettings*.json`; the project structure and
   the links are checked; the architecture diagram is extended to the whole system; the ADR index
   intro (which still stops at feature 003) is corrected. A fresh-clone run proves the README steps.
2. **`docs/operations/secrets.md` (`SEC-04`, R100–R103).** The three secret settings, how a deployed
   environment supplies each (as environment variables written by the platform's secret store), how
   to rotate, and the startup checks that really exist. Evidence: a gitleaks scan of full history and a
   gitleaks scan of the built image's filesystem, run locally with the same pinned scanner as CI.
3. **`docs/integrations.md` (`INT-08`, R104–R106).** One entry per deferred integration (interface,
   provider-code location, emulator, tenant rule, files that stay unchanged) and the payment gateway as
   the worked example. Evidence: the package references of Domain and Application, plus the existing
   architecture tests, with the one gap stated (R104).
4. **Compliance report finished (`OPS-04`, R107–R108).** Counts reconciled (54 = 50 + 4, 11 not
   counted, 65 in total), the four rows closed with a stated basis, the evidence section replaced
   with this feature's runs, and the checklist's `Notes / evidence` for the four items pointing to it.

Two findings from reading the code shape the plan. The startup checks refuse a missing connection
string, an empty payments key, development signing keys and the simulated provider outside
development, but nothing detects a *placeholder* value, so the secrets document says so and the spec
wording was narrowed (R103, already applied in the spec). CI scans history but not the image, and adding that to the pipeline is not
docs-only, so the image scan is recorded as local evidence and the pipeline gap is listed as a
follow-up (R100, FR-002).

## Technical Context

**Language/Version**: Markdown. The documented system is C# 14 / .NET 10 (unchanged).

**Primary Dependencies**: none added. Verification uses tools already in the repository's workflow:
`dotnet` (restore, build, test, `dotnet list package`, format), Docker, and the pinned gitleaks image
from `.github/workflows/ci.yml`.

**Storage**: N/A (no data or schema change).

**Testing**: no test is added or changed (FR-001). The existing suites are run once to record the
evidence: unit, architecture and integration tests (`Category!=Performance`), coverage gate 80 %.
Document checks are run with throwaway scripts kept outside the repository (R98).

**Target Platform**: documentation read on GitHub or in an editor; the fresh-clone check runs on
Windows 11 with Docker (spec assumption).

**Project Type**: Documentation-only change to a web-service repository.

**Performance Goals**: N/A.

**Constraints**: `git diff --name-only` for the feature contains only `README.md`, `docs/**`,
`backend-scaffold-checklist.md` (the four `Notes / evidence` lines) and `specs/007-*/**` (SC-010).
Requirement text and IDs never change (FR-026). If a gap needs a non-docs change, work stops and the
gap is recorded (FR-002).

**Scale/Scope**: 4 checklist items, 2 new documents, 3 edited documents (README, architecture, ADR
index), 1 edited report, 1 checklist file (four evidence lines), 54 report rows reconciled.

## Constitution Check

*GATE: passed before Phase 0 and re-checked after Phase 1 (below).*

| Principle | Result | Notes |
|---|---|---|
| I. Clean Architecture | Pass | No code change. `docs/integrations.md` documents the existing rule: provider code only in Infrastructure behind Application interfaces. It adds the one honest statement that no automated test names cloud libraries yet (R104). |
| II. Tenant isolation | Pass | No code change. Each seam entry carries its tenant-scoping rule (cache key, file path, job, message). |
| III. Secure by default | Pass | The deliverable *is* this principle's `SEC-04` clause. No secret enters any file; evidence scans prove it. See Complexity Tracking for the one interpretation of "reads from AWS Secrets Manager". |
| IV. Audit trail and data integrity | Pass | No change. |
| V. Uniform API contract | Pass | No change. |
| VI. Observable and resilient | Pass | No change. The payment gateway is documented as the worked example of `INT-03`. |
| VII. Verified quality and delivery | Pass | Delivers `DEL-05` (README steps proven from a fresh clone, architecture diagram and ADRs) and `OPS-04` (report lists every `Yes` item with files and tests). An item is closed only when its *How to verify* step has run. |
| VIII. Frontend apps | N/A | Backend/docs feature. The report does not list `WEB-` items until 008 starts. |

**Post-design re-check**: unchanged. The design adds no code, setting, dependency or pipeline step.
**Owner decision (recorded after `/speckit-analyze`)**: the constitution (Principle III) says deployed
environments "read secrets from AWS Secrets Manager". The owner confirmed that supplying secrets as
environment variables filled by the platform from the store (see Complexity Tracking) satisfies
`SEC-04`; no in-process provider is required and the constitution is not amended. The `SEC-04` report
row and `docs/operations/secrets.md` state this reading. The checklist's *How to verify* (repository and
image scan find no secrets) is unaffected. `INT-08` is satisfied by the documented contract (R104).

## Project Structure

### Documentation (this feature)

```text
specs/007-docs-compliance-closure/
├── plan.md              # This file
├── research.md          # Phase 0: decisions R97–R110
├── data-model.md        # Phase 1: the document and evidence records this feature produces
├── quickstart.md        # Phase 1: how to verify each of the four items by hand
├── contracts/
│   ├── documents.md             # Required outline and content rules of each new or edited document
│   └── compliance-report.md     # Required structure of docs/compliance-report.md after this feature
├── checklists/requirements.md   # Spec quality checklist (from /speckit-specify)
└── tasks.md             # Phase 2 output (/speckit-tasks, not created here)
```

### Source Code (repository root)

No source code changes. Files this feature creates or edits:

```text
README.md                                  # edited: reconcile table, structure, links, add pointers
backend-scaffold-checklist.md              # edited: Notes / evidence of DEL-05, OPS-04, SEC-04, INT-08 only
docs/
├── architecture.md                        # edited: whole-system diagram, decisions list, pointer to integrations
├── integrations.md                        # NEW (INT-08)
├── compliance-report.md                   # edited (OPS-04): counts, four rows, evidence, not-counted list
├── adr/README.md                          # edited: intro and index completeness
└── operations/
    └── secrets.md                         # NEW (SEC-04)
```

**Structure Decision**: Operator material stays under `docs/operations/` beside `jobs.md` and
`organizers.md`, so `secrets.md` goes there. `integrations.md` is design material for developers and
sits beside `architecture.md`, which links to it from "Phase 2 seams" instead of growing a second
copy of the table. No new ADR is needed: no decision is made that changes the design (R110).

## Complexity Tracking

| Item | Why it is noted | Why not a violation |
|---|---|---|
| "Deployed environments read secrets from AWS Secrets Manager" is met by the platform injecting environment variables, not by an in-process secrets-manager configuration provider | The constitution and checklist say deployed environments read secrets from the secret store. Wiring a provider into the app is a code change and is out of scope here (FR-001). | The checklist example is an example, and the requirement ("config files hold no secret values; secrets come from the store") is met by the supply contract: the service reads `Database__ConnectionString` and `Payments__ApiKey` from its environment, which the platform fills from the store. Recorded in R102 and in the `SEC-04` report row. Owner confirmed this reading. If an in-process provider is ever wanted, that is a later code feature. |
| `SEC-04` and `INT-08` are marked Pass with no deployed environment and no cloud adapter | Their *How to verify* steps can be run now (scan, package list); what cannot be run is a live read from a real store. | The report row states the basis and the limit in the same cell (FR-022, FR-034); the live read is listed with the Phase 3 deployment items. |
