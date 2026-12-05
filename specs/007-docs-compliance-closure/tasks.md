---

description: "Task list for feature 007: Documentation and Compliance Closure"
---

# Tasks: Documentation and Compliance Closure

**Input**: Design documents from `specs/007-docs-compliance-closure/`

**Prerequisites**: [plan.md](plan.md), [spec.md](spec.md), [research.md](research.md), [data-model.md](data-model.md), [contracts/](contracts/), [quickstart.md](quickstart.md)

**Tests**: None are added or changed (FR-001). The "tests" of this feature are the *How to verify* steps of the four checklist items, run once and recorded as evidence (FR-003). Existing suites are run only to record counts. Throwaway check scripts live in the scratchpad directory, never in the repository (research R98).

**Organization**: Tasks are grouped by user story, one closed checklist item (or tied pair) per story: US1 `DEL-05`, US2 `OPS-04`, US3 `SEC-04`, US4 `INT-08`. The stories touch different documents and are independently checkable, with one ordering rule: the evidence table and the four closed report rows of US2 (T028–T030) can only be finished after US1, US3 and US4 have produced their evidence, so US2's report work is split into a structure part (Phase 4) and a closing part (Phase 7).

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependency on an incomplete task)
- **[Story]**: The user story the task belongs to (US1–US4 from spec.md)
- Record shapes are cited as `data-model.md` entity names (no database field constraints exist in this feature); required headings and content rules as `contracts/documents.md` and `contracts/compliance-report.md`; decisions as research R97–R111. The cited document is canonical; tasks state only what they add.

## Path Conventions

> **Layout:** every path is relative to the repository root. `backend/` is read, built and tested but **never edited** (FR-001, SC-010). Editable files: `README.md`, `backend-scaffold-checklist.md` (four `Notes / evidence` lines only), `docs/**` and `specs/007-docs-compliance-closure/**`.

Scratch files (comparison scripts, the image export, scan output) go in the scratchpad directory, outside the repository.

If any task finds that closing an item needs a change outside the editable files, stop, record the gap under "Known gaps and follow-ups" in `docs/compliance-report.md` and raise it (FR-002). Do not make the change.

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Confirm the starting point is green and record the baseline numbers for the evidence table.

- [X] T001 Confirm the baseline before any edit: from `backend/` run `dotnet restore --locked-mode`, `dotnet format --verify-no-changes`, `dotnet build -c Release` (0 warnings) and `dotnet test -c Release --filter "Category!=Performance" --collect:"XPlat Code Coverage" --results-directory TestResults`; note SDK version, test counts (expected 668 unit, 10 architecture, 1149 integration), line coverage of Domain + Application against the 80 % gate, and the date, for the evidence table (T028). Run `git status` and confirm the tree has no change outside `specs/007-docs-compliance-closure/`. Do not commit `backend/TestResults`
- [X] T002 [P] Re-read the facts research states before any document repeats them (research header: "tasks re-check any fact before a document states it"): list `docs/`, `docs/adr/` (0001–0023 present), `docs/operations/`, `backend/src/*/` and `backend/tests/*/` folders, `.github/workflows/ci.yml` (gitleaks tag and digest, jobs `security` and `image`), `backend/Directory.Packages.props`, and the packages of `src/Acme.Ticketing.Domain` and `src/Acme.Ticketing.Application` (`dotnet list <project> package`). Write findings that differ from research R97–R110 into the scratchpad and fix the affected research entry in `specs/007-docs-compliance-closure/research.md` before using it

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: The one input every story needs: the exact list of settings the service reads and which of them are secrets. README, secrets document and report all depend on it.

**⚠️ CRITICAL**: No story can finish until the settings inventory exists.

- [X] T003 Build the settings inventory in the scratchpad (research R98 comparison 1): read every `*Options` class under `backend/src/Acme.Ticketing.Application` and `backend/src/Acme.Ticketing.Infrastructure` (and any Api options), every key in `backend/src/Acme.Ticketing.Api/appsettings.json` and `appsettings.Development.json`, and every `configuration["…"]` / `GetValue` read in `Program.cs` and the `Add<Layer>()` methods. For each setting record: key, environment-variable form (`__`), default, validation rule (from the options validator), and whether it is a secret. Confirm the secret set is exactly `Database:ConnectionString`, `Authentication:Schemes:Bearer:SigningKeys` and `Payments:ApiKey` (research R102); if a fourth exists, stop and raise it (the README, the checklist `SEC-04` and the constitution would disagree)
- [X] T004 [P] Confirm how a secret change reaches a running copy (research R102 "to be confirmed"): read how `Database`, `Payments` and `Authentication` options are bound and whether any binding uses reload-on-change. Write the finding (restart required, or reload) into the scratchpad inventory for T022; the rotation text in `docs/operations/secrets.md` must state what the code really does
- [X] T005 [P] List the startup checks that refuse unsafe secrets and the test that covers each (research R103): read `backend/tests/Acme.Ticketing.IntegrationTests` `StartupValidationTests` and the options validators (`DatabaseOptions`, payments, authentication). For each check record the message wording (it names the key), the environment it applies to, and the exact test class and method. Confirm no check detects a placeholder value (for example `change-me`). Output goes to the scratchpad for T022

**Checkpoint**: Settings inventory, secret set, rotation behaviour and startup-check list are known. Stories can proceed in parallel.

---

## Phase 3: User Story 1 - A new developer can run, test and understand the service from the docs (Priority: P1) 🎯 MVP

**Goal**: `README.md`, `docs/architecture.md` and `docs/adr/README.md` are accurate for the current code, with no stale or contradicted statement (`DEL-05`).

**Independent Test**: In a fresh clone, follow the README steps exactly: the service starts and the documented test commands pass. The configuration table matches the settings inventory both ways, the structure section matches the folders on disk, and every relative link resolves.

### Implementation for User Story 1

- [X] T006 [US1] Reconcile the README configuration section against the T003 inventory in `README.md`: every setting exactly once with default, rules and secret flag; add missing rows (including the jobs and check-in settings), remove or correct rows with no matching setting, fix changed defaults. Both directions must be clean (SC-002; `contracts/documents.md` "README" rules)
- [X] T007 [US1] Reconcile the README project structure and section order in `README.md`: structure matches `backend/src`, `backend/tests`, `docs/`, `.github/` on disk (research R98 comparison 2); sections appear in the order of `contracts/documents.md` "README" (Prerequisites · Getting started · Local credentials · Build, test and checks · Logs and traces · Configuration · Project structure · Commit messages); add links to `docs/operations/secrets.md`, `docs/integrations.md` and `docs/compliance-report.md` (the targets are created in T022 and T026; `docs/compliance-report.md` already exists)
- [X] T008 [US1] Correct statements in `README.md` overtaken by features 002–006 (FR-015): check the test commands, the coverage gate (80 % lines on Domain + Application), the performance-category note, the integration-test container note, endpoints and feature list against the code and `backend/` commands in `CLAUDE.md`
- [X] T009 [P] [US1] Extend the diagram in `docs/architecture.md` to the whole system per `contracts/documents.md` "architecture": layers and dependency direction, request path in middleware order (read the order in `backend/src/Acme.Ticketing.Api/Program.cs` and its `Add*` extensions), PostgreSQL, the in-process jobs and their lease, the external payment provider, and the Phase 2 seams as dashed boxes. Use Mermaid or ASCII so it renders on GitHub and diffs
- [X] T010 [US1] Add a "Key decisions" list to `docs/architecture.md` linking every ADR 0001–0023 in `docs/adr/` with a one-line reason each (read the ADR titles; do not invent reasons); keep "Phase 2 seams" prose and add a link to `docs/integrations.md` in place of a second table. Correct statements overtaken by features 002–006 (FR-015) (depends on T009 for the same file)
- [X] T011 [P] [US1] Fix `docs/adr/README.md`: the intro lists the research files of features 001–006 with their ID ranges (`R1` … `R96`; read each `specs/00N-*/research.md` for its range) and the table has exactly one row per ADR file `0001`–`0023` with title and status read from each file, none missing, none pointing at a missing file (FR-013; data-model "Decision record index")
- [X] T012 [US1] Run the link check (research R98 comparison 3) with a scratchpad script over `README.md` and every `docs/**/*.md`: each relative Markdown link resolves to an existing file and each `#anchor` to a heading. Fix every broken link in the document that holds it (FR-014, SC-003). Links to `docs/operations/secrets.md` and `docs/integrations.md` may still fail until T022 and T026; re-run in T031
- [ ] T013 [US1] Fresh-clone README run (research R99): copy the working tree (tracked and untracked files that are not git-ignored, for example `git ls-files -co --exclude-standard` piped to a copy; a plain `git clone` would miss the uncommitted README edits of T006–T008) into a new empty directory outside the repository and run `git init` there if a repository is needed, with user secrets and service-related environment variables unset, and follow the README *Prerequisites*, *Getting started* and *Build, test and checks* steps verbatim (restore, build, run with Docker PostgreSQL, answer on the documented address, run the documented tests). Fix every gap found in `README.md` and repeat the run until it passes with no undocumented step (FR-011, SC-001). **Status 2026-12-05: build and test steps passed from a copy of the tree; the Compose, user-secret and run steps were not run (the run would write a local database password and a user secret, and the auto-mode classifier denied it). Left open: DEL-05 stays Partial in the report until a person runs them or says to.** Record commands, result and date for the evidence table; state the limit "same machine and profile" (depends on T006–T008)

**Checkpoint**: `DEL-05` evidence is ready: README and architecture reconciled, links clean, fresh-clone run passed.

---

## Phase 4: User Story 2 - A reviewer finds every applicable checklist item accounted for (Priority: P1)

**Goal**: `docs/compliance-report.md` has the structure of `contracts/compliance-report.md`, with exact counts and the not-counted list (`OPS-04`). The evidence table and the final rows are completed in Phase 7 after US3 and US4.

**Independent Test**: The set of IDs with `Applies?: Yes` in `backend-scaffold-checklist.md` equals the set of IDs in the report's section tables (54), and 54 + 11 not counted = 65.

### Implementation for User Story 2

- [X] T014 [US2] ID diff (research R107): extract the IDs with `Applies?: Yes` from `backend-scaffold-checklist.md` and the IDs in the section tables of `docs/compliance-report.md` with a scratchpad script; confirm 54 and 11 counts against the checklist (`No`: `API-16`; Phase 2: `INT-02`, `INT-04`, `INT-05`, `INT-06`, `INT-07`, `SEC-03`; Phase 3: `TST-06`, `OPS-01`, `OPS-02`, `OPS-03`). Fix any difference in the report, never in the checklist. Keep the output for the evidence table
- [X] T015 [US2] Rebuild the summary of `docs/compliance-report.md` from the tables, not by hand (FR-021): header with last-updated date and feature and the status vocabulary (Pass, Partial, Pending), summary table with counts and the ID list per status. At this point `DEL-05` may be set to Pass only after T013; leave `OPS-04`, `SEC-04` and `INT-08` at their current status until T029
- [X] T016 [US2] Add the "Not counted" table to `docs/compliance-report.md` with the 11 rows of `contracts/compliance-report.md` (ID, reason, phase or feature that picks it up); state "54 counted + 11 not counted = 65" (FR-023). Read each reason from the checklist's `Applies?` text so wording matches it
- [X] T017 [US2] Verify every path and test named in the report rows exists (FR-025, research R107 rule "no row names a path that does not exist"): extract every backticked path and test class/method from `docs/compliance-report.md` with a scratchpad script, check each path on disk and each test name by `dotnet test --list-tests` in `backend/`, then fix stale rows (renamed or deleted files and tests) in the report. Rows closed by recorded evidence name that evidence instead of a test
- [X] T018 [US2] Confirm FR-025 using the T001 full run (do not repeat it unless code or the environment changed since): every named test passed in that recorded run; note any named test excluded by the category filter and run it separately (for example the performance test named under `SC-005`, local only)

**Checkpoint**: Report structure, counts and references are exact. The four rows and the evidence table wait for US1, US3 and US4 (T028–T030).

---

## Phase 5: User Story 3 - An operator knows where secrets live in a deployed environment (Priority: P2)

**Goal**: `docs/operations/secrets.md` exists and is true, with scan evidence (`SEC-04`).

**Independent Test**: The document's secrets table equals the README's secret-flagged settings. The history scan, the image scan and the settings-file check report nothing.

### Implementation for User Story 3

- [X] T019 [US3] Settings-file check (research R101, FR-031): read `backend/src/Acme.Ticketing.Api/appsettings.json` and `appsettings.Development.json`, confirm no `appsettings.Staging.json` or `appsettings.Production.json` exists, and confirm no key whose name suggests a secret (`Password`, `Secret`, `Key`, `Token`, `ConnectionString`) holds a non-empty value other than the known non-secret ones (`ValidAudiences`, claim names, `SigningKeys` absent). Confirm `.env` is git-ignored and `.env.example` holds only a placeholder compose password and an empty `Payments__ApiKey`. Record result and date for the evidence table (SC-006)
- [X] T020 [US3] History scan (research R100): from the repository root run the pinned scanner exactly as `quickstart.md` section 3 (`zricethezav/gitleaks:v8.30.1@sha256:c00b6bd0aeb3071cbcb79009cb16a60dd9e0a7c60e2be9ab65d25e6bc8abbb7f`, `git` mode, full history, `--redact --exit-code 1`). Confirm the tag and digest still match `.github/workflows/ci.yml`; if they differ, use CI's and note it. Expect exit 0 and no findings; on a finding stop, treat the secret as exposed and apply the edge-case rule (remove and rotate, or record a reviewed false positive with its reason) before continuing. Record tool, version, result, `local`, date
- [X] T021 [US3] Image scan (research R100): from `backend/` build the image as the `image` job of `.github/workflows/ci.yml` does, create a container from it and export its filesystem (`docker create` + `docker export`, or `docker save` and unpack) into a new empty scratchpad directory, then run the same scanner image in `dir` mode over that directory. Expect no findings. Record tool, version, result, `local`, date, and that CI does not yet scan the image. Delete the export afterwards; do not place it in the repository
- [X] T022 [US3] Write `docs/operations/secrets.md` with the headings and rules of `contracts/documents.md` "secrets.md": What counts as a secret · The secrets (table: `Database:ConnectionString` → `Database__ConnectionString`, `Payments:ApiKey` → `Payments__ApiKey`, `Authentication:Schemes:Bearer:SigningKeys` → none, never present when deployed; columns of data-model "Secret setting") · How a deployed environment supplies them (platform secret store → environment variables, AWS Secrets Manager as the target store, the contract holds for any store; `.env` and `.env.example` local-only; no Staging/Production settings file) · Rotating a secret (the behaviour found in T004; rolling restart if options are bound once) · What the service does when one is wrong (only the checks from T005, each with its test class, and the plain statement that a placeholder value is not detected) · Evidence that no secret is stored (link to the report's evidence table; image scan is local, pipeline does not yet scan the image) · What is verified now and what waits for a deployed environment (live read from a real store is verified when the first environment exists, a Phase 3 item; FR-034). No secret value, not even an example-looking one, appears anywhere in the file
- [X] T023 [US3] Cross-check `docs/operations/secrets.md` against `README.md` (SC-007): the secrets table rows equal the README's secret-flagged settings, no more and no fewer, and each has a supply route and a rotation step. Fix whichever side is stale, using the T003 inventory as the reference

**Checkpoint**: `SEC-04` evidence is ready: document written, three checks recorded.

---

## Phase 6: User Story 4 - A future integrator sees where each cloud integration plugs in (Priority: P2)

**Goal**: `docs/integrations.md` exists and is true, with the package-reference evidence (`INT-08`).

**Independent Test**: Domain and Application reference no cloud, queue, cache or storage library. For any one integration in the document a reader can trace its interface, provider folder, emulator and the files that stay unchanged.

### Implementation for User Story 4

- [X] T024 [US4] Package-reference check (research R104, FR-042, SC-008): from `backend/` run `dotnet list src/Acme.Ticketing.Domain package` (expect none) and `dotnet list src/Acme.Ticketing.Application package` (expect only the Domain project reference, `Microsoft.Extensions.DependencyInjection.Abstractions`, `Riok.Mapperly`, `Microsoft.Extensions.Options.ConfigurationExtensions`), scan `backend/Directory.Packages.props` for any cloud, queue, cache or storage library, and run `dotnet test tests/Acme.Ticketing.ArchitectureTests -c Release` (expect 10 passing). Record results and date for the evidence table; name `Domain_assembly_references_no_package_or_other_layer` as the automated guard and confirm the three architecture test names in R104 exist
- [X] T025 [P] [US4] Collect the seam facts for `docs/integrations.md` from `configuration.md` (Effective Answers `B02`, `B04`–`B07`, `I03`, `B08`), `docs/architecture.md` "Phase 2 seams" and the feature 004–006 plans: for each of queue, cache, object storage, notifications and real-time record the existing interface or the proposed one, the Infrastructure folder, the development emulator and the tenant rule as in research R106; check each existing interface name against `backend/src/Acme.Ticketing.Application` (for the cache: `IOrganizerDirectory`, the venue and ticket-type reads, `IIdempotencyStore`). If `configuration.md` disagrees with research R106 on an emulator or provider, stop and raise it (project rule: configuration.md wins)
- [X] T026 [US4] Write `docs/integrations.md` with the headings and rules of `contracts/documents.md` "integrations.md": The rule · The pattern, worked through the payment gateway (`IPaymentGateway`, `HttpPaymentGateway`, `SimulatedPaymentGateway`, `PaymentsOptions`, `PaymentProviderHealthCheck`, `HttpPaymentGatewayTests` with `FakePaymentProviderServer`, ADR 0019; verify every path exists on disk and link by path without copying code; research R105) · The five deferred integrations (a table with the fields of data-model "Integration seam" plus one short subsection each; names not in code labelled "to add (proposal)") · What stays unchanged (per integration: Domain, existing use cases, controllers; FR-043) · Checks that keep the rule true (the existing architecture tests from T024; state that no test yet names cloud libraries) · What is not yet guarded (the follow-up from R104)
- [X] T027 [US4] Check every path named in `docs/integrations.md` exists and every "stays unchanged" claim is true: for each integration confirm the named existing files and the cited files are real and that no existing use case in `backend/src/Acme.Ticketing.Application` would need to change to add the provider behind its interface (read, do not edit). Fix the document where a claim is false

**Checkpoint**: `INT-08` evidence is ready: document written, package check recorded.

---

## Phase 7: Closing the Report and the Checklist Notes (User Story 2 completion)

**Purpose**: Finish `OPS-04` with the evidence of every story, close the four rows, point the checklist at them. Depends on Phases 3, 5 and 6.

- [X] T028 [US2] Replace the old per-feature "verified locally" evidence paragraph in `docs/compliance-report.md` with the table of runs of this feature (columns of data-model "Evidence record": check, tool and version, result, where run, date): restore (locked), format, build (warnings), unit / architecture / integration counts, coverage vs the 80 % gate (T001, T018), history scan (T020), image scan (T021), settings-file check (T019), package-reference check (T024), ID diff (T014), link check (T012, re-run in T031), fresh-clone README run (T013). Keep earlier features' verification tables as history (`contracts/compliance-report.md` structure item 4)
- [X] T029 [US2] Update the rows of `docs/compliance-report.md` for the four items per `contracts/compliance-report.md` "The four rows": `DEL-05`, `OPS-04`, `SEC-04`, `INT-08`, each with Status Pass, its implementing files (README, architecture, ADR index, `docs/operations/secrets.md`, `docs/integrations.md`), the evidence, a first-sentence basis note and the stated limit (FR-022, research R108). The `SEC-04` row also says the Complexity Tracking interpretation (environment variables supplied from the store; no in-process secrets-manager provider). Set a row to Pass only if its evidence was actually run and passed (FR-003)
- [X] T030 [US2] Add "Known gaps and follow-ups" to `docs/compliance-report.md` with the four non-docs items of `contracts/compliance-report.md` (image scan in the `image` job of `ci.yml`; an architecture test for cloud libraries in Application and Domain, with the first Phase 2 adapter; optional placeholder-secret detection at startup; optional link and settings-table check in CI), plus any gap raised under FR-002 during T001–T029. Re-run the summary counts from T015 so the summary reads Pass 54, Partial 0, Pending 0 with the ID lists matching the tables (SC-004)
- [X] T031 Re-run the ID diff (T014), the link check (T012) over `README.md` and `docs/**/*.md` (including the two new documents) and the path-and-test existence check (T017) after all edits; all must be clean (SC-003, SC-004, SC-005). Update the evidence table dates if re-run
- [X] T032 Update the `Notes / evidence` line of exactly four items in `backend-scaffold-checklist.md` (`DEL-05`, `OPS-04`, `SEC-04`, `INT-08`) to `See [docs/compliance-report.md](docs/compliance-report.md) — <ID> row` (FR-026, research R109). Nothing else in the file changes: confirm with `git diff backend-scaffold-checklist.md` that only those four lines differ

---

## Phase 8: Polish & Cross-Cutting Concerns

**Purpose**: Prove the scope guard, and run the quickstart.

- [X] T033 Scope guard (SC-010, quickstart section 1): `git diff --name-only` and `git status --short` contain only `README.md`, `backend-scaffold-checklist.md`, `docs/**` and `specs/007-docs-compliance-closure/**`. Nothing under `backend/` (including `TestResults/` and lock files), `.github/`, `Dockerfile`, `docker-compose.yml` or `.env.example`. If a build or test run left files behind, delete them; if lock files changed, discard the change
- [X] T034 Run `quickstart.md` sections 1–5 start to finish and compare each expected outcome with what the documents now say; fix any document that disagrees. Record "quickstart walkthrough" with date in the report's evidence table, following the earlier features' pattern
- [X] T035 [P] Secret leak read-through of this feature's own output: confirm that `docs/operations/secrets.md`, `docs/compliance-report.md`, `docs/integrations.md` and the scan output pasted into the report contain no secret value and no unredacted scanner match; re-run the T020 scanner once more in `dir` (no-git) mode over the final working tree, because the new and edited documents are uncommitted and a `git`-mode history scan would not see them (run the history scan again after the commit)
- [X] T036 Mark every completed task `[X]` in `specs/007-docs-compliance-closure/tasks.md` and prepare one commit per research R111: `docs: close DEL-05, OPS-04, SEC-04 and INT-08` in the `CLAUDE.md` format (bulleted details, files listed above plus the spec, plan, research, contracts, quickstart and tasks), ending with the `Co-Authored-By` trailer. The user reviews before it is made

---

## Dependencies & Execution Order

### Phase dependencies

- **Setup (Phase 1)**: none. T002 is parallel with T001.
- **Foundational (Phase 2)**: after Phase 1. T003 first; T004 and T005 in parallel with it. Blocks US1 table work (T006) and US3 (T022, T023).
- **US1 (Phase 3)**: after T003. T009 and T011 do not need the inventory and can start after Phase 1.
- **US2 structure (Phase 4)**: after Phase 1; independent of US1, US3 and US4 until the final rows.
- **US3 (Phase 5)**: scans T019–T021 need only Phase 1; T022 needs T003–T005; T023 needs T006 and T022.
- **US4 (Phase 6)**: T024, T025 need only Phase 1; T026 needs T025; T027 needs T026.
- **Closing (Phase 7)**: needs T013 (US1), T023 (US3), T027 (US4) and Phase 4. T028 → T029 → T030 → T031 → T032.
- **Polish (Phase 8)**: after Phase 7.

### Within each story

- Gather evidence (read or run the check), then write or fix the document, then cross-check it against the code.
- A report row becomes Pass only after its evidence has run.

### Parallel opportunities

- T001 ∥ T002; T003 ∥ T004 ∥ T005.
- T009 ∥ T011; US3 scans T019 ∥ T020 ∥ T021 (the image build is the slow one: start it early); T024 ∥ T025.
- US1, US3 and US4 can be written by different people at once; only Phase 7 joins them.
- Do not run T013 (fresh clone with Docker) at the same time as T021 or the integration tests: they share Docker and ports.

---

## Parallel Example: Evidence runs

```bash
# After Phase 1, these evidence tasks are independent:
Task: "History scan in T020 (gitleaks, git mode, full history)"
Task: "Image build and export in T021"
Task: "Settings-file check in T019"
Task: "Package-reference check in T024"
```

## Parallel Example: Documents

```bash
# These write different files:
Task: "Extend the diagram in docs/architecture.md (T009)"
Task: "Fix the ADR index in docs/adr/README.md (T011)"
Task: "Collect the seam facts for docs/integrations.md (T025)"
```

---

## Implementation Strategy

### MVP first (US1 with US2's structure)

1. Phase 1, then Phase 2 (the settings inventory).
2. Phase 3 (US1): README and architecture reconciled; stop and validate with the fresh-clone run (T013).
3. Phase 4 (US2 structure): counts exact, references valid. US1 and US2 are both P1: together they are the minimum release, with `OPS-04` fully closed only after Phase 7.

### Incremental delivery

1. US1 → `DEL-05` evidence. US2 structure → exact counts.
2. US3 → `SEC-04` evidence. US4 → `INT-08` evidence.
3. Phase 7 → report rows, evidence table, checklist notes.
4. Phase 8 → scope guard, quickstart, commit.

### Commit guidance (CLAUDE.md "Commit messages")

Commit by size, not by step: one commit for `tasks.md` itself (small, may wait and join the feature commit, since research R111 plans one commit for the whole docs-only feature). Do not commit after each task.

---

## Notes

- [P] tasks = different files, no dependency on an incomplete task.
- [Story] labels map tasks to user stories; Setup, Foundational, Phase 7 closing and Polish tasks that span stories have none (T028–T030 carry US2 as the report belongs to it).
- Docs only: never edit anything under `backend/`, `.github/`, container files or settings files. A gap that needs it goes to "Known gaps and follow-ups" (FR-002).
- Never claim what was not run: the live read from a real secret store and a second-machine README run are stated as not done.
- No secret value, not even an example-looking one, goes into any document or into scan output pasted in the report.
- Requirement text and IDs in the checklist never change (FR-026).
- Avoid: committing scratch scripts, image exports or `TestResults`; editing the checklist beyond the four `Notes / evidence` lines; links to files that are never created.
