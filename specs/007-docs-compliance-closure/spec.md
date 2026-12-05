# Feature Specification: Documentation and Compliance Closure

**Feature Branch**: `007-docs-compliance-closure`

**Created**: 2026-12-05

**Status**: Draft

**Input**: User description: "close DEL-05, OPS-04, SEC-04, INT-08; docs only"

## User Scenarios & Testing *(mandatory)*

Actors in this feature:

- **New developer**: joins the project, clones the repository and wants to run, test and understand the service without asking anyone.
- **Operator**: deploys and runs the service in a staging or production environment and needs to know where secrets live and how they reach the service.
- **Reviewer / auditor**: checks the project against the backend checklist and needs one place that says, for every applicable item, whether it passes, where it is built and which tests cover it.
- **Future integrator**: adds one of the deferred Phase 2 integrations (queue, cache, object storage, notifications, real-time) and needs to know where it plugs in without reworking existing code.

Terms used in this spec:

- **The four items**: `DEL-05` (README and architecture docs), `OPS-04` (compliance report), `SEC-04` (secrets outside source code in deployed environments) and `INT-08` (cloud integrations behind application interfaces). They are the last four backend checklist items with `Applies?: Yes` that are not yet marked Pass.
- **Docs only**: this feature changes documentation files and the checklist/report records. It adds or changes no product code, no settings files, no database migration and no pipeline definition. It may run existing checks and scans and record their results.
- **Evidence**: for each item, the "How to verify" step from the checklist, run and recorded with its result.

The four items are independent of one another. Each user story below closes one item (or one closely tied pair) and can be delivered and checked on its own.

### User Story 1 - A new developer can run, test and understand the service from the docs (Priority: P1)

A developer with a clean machine follows the README from top to bottom: prerequisites, running locally, running the tests, the configuration table and the project structure. They then open the architecture document and find one diagram of the whole system and the key decisions, each linked to its decision record. Feature 001 to 006 delivered parts of these documents; this story completes and reconciles them so that nothing is stale, missing or contradicted by another page.

**Why this priority**: The README is the first thing every other audience reads. A wrong or missing step costs every newcomer time, and the other three items refer to it.

**Independent Test**: On a machine that has only the prerequisites listed in the README, follow its steps exactly (run locally, run the tests) with no other help. Both succeed. Then compare the README configuration table with the settings the service actually reads, and the project structure section with the folders on disk: they match.

**Acceptance Scenarios**:

1. **Given** a clean machine with the documented prerequisites, **When** a developer follows the "run locally" steps in order, **Then** the service starts and answers on the documented address without any undocumented step.
2. **Given** the same machine, **When** the developer follows the "tests" steps, **Then** the documented commands run the full suite and the documented thresholds (coverage gate, performance tests kept apart) are accurate.
3. **Given** the README configuration table, **When** it is compared with every setting the service reads, **Then** each setting appears exactly once with its default, rules and whether it is a secret, and no listed setting is unknown to the service.
4. **Given** the architecture document, **When** a reader looks for the system diagram and the list of key decisions, **Then** the diagram shows every layer, every Phase 1 capability delivered by features 001 to 006 and the deferred Phase 2 seams, and every decision record is listed and reachable from the document.
5. **Given** any relative link in the README, the architecture document or the decision-record index, **When** it is followed, **Then** it reaches an existing file or heading.

---

### User Story 2 - A reviewer finds every applicable checklist item accounted for (Priority: P1)

A reviewer opens the compliance report and sees every backend checklist item whose `Applies?` is Yes (54 items) with a result, the files that implement it and the tests that cover it. After this feature the summary has no Partial or Pending rows: all 54 are Pass, each with evidence that was actually run, and every row that was closed by documentation says so. The report also records deliberately excluded items (not applicable and deferred phases) so that its counts reconcile with the checklist.

**Why this priority**: The report is the audit record the whole project is judged by. It can only be finished after the other three items are closed, but it is the deliverable a reviewer asks for first.

**Independent Test**: Count the checklist items with `Applies?: Yes` and compare the list with the report's rows: the same set of IDs, no extra, none missing. Pick any five rows at random and confirm that each named file exists and each named test class exists and passes.

**Acceptance Scenarios**:

1. **Given** the checklist and the report, **When** the IDs with `Applies?: Yes` are compared with the IDs in the report, **Then** the two sets are identical and every row has a result, at least one implementing file or document, and covering tests or recorded evidence.
2. **Given** the report summary, **When** it is read, **Then** the counts for Pass, Partial and Pending add up to 54, with Partial and Pending at zero, and the lists of IDs match the per-section tables below it.
3. **Given** a row that was closed by documentation or by a recorded scan rather than by an automated test, **When** it is read, **Then** the row says which of the two it is and where the evidence is.
4. **Given** the items not counted (the one marked No, the Phase 2 deferrals, the Phase 3 deferrals), **When** the report is read, **Then** each is listed with its reason and the feature or phase that will pick it up, and the totals reconcile with the full checklist of 65 items.
5. **Given** the report's evidence section, **When** it is read, **Then** it names the commands run, their results (test counts, coverage, warnings) and the date, and states clearly which runs are local and which are in the build pipeline.

---

### User Story 3 - An operator knows where secrets live in a deployed environment (Priority: P2)

An operator preparing a staging or production environment reads one document that lists every secret the service needs, says that each comes from the environment's secret store and never from a file in the repository or the container image, and shows how to supply, rotate and check each one. They can also see the evidence that the repository, its history and the built image contain no secret value, and that the service refuses to start in a deployed environment with a missing or unsafe secret.

**Why this priority**: It closes `SEC-04` and protects the most sensitive part of any deployment, but it only matters once someone deploys, so it ranks just below the developer and reviewer stories.

**Independent Test**: Take the list of secrets in the document and compare it with the settings marked as secret in the README: the lists are identical. Run the repository and image scans and read the settings files meant for deployed environments: the scans report nothing, and the files hold no secret value.

**Acceptance Scenarios**:

1. **Given** the secrets document, **When** it is compared with the README configuration table, **Then** every setting marked as a secret is listed in the document, with how it is supplied in a deployed environment, and nothing else is listed as one.
2. **Given** the settings files used for staging and production, **When** they are read, **Then** they contain no password, key, token or connection string with credentials.
3. **Given** the repository (full history) and the built container image, **When** the secret scans documented in the report are run, **Then** both report no finding, and the result and the scanner version are recorded.
4. **Given** a deployed environment where a required secret is missing or a development-only secret is present, **When** the document's "what happens" section is read, **Then** it states that the service refuses to start and names the settings checks that enforce it, each pointing to the test that covers it, and it says that a placeholder value is not detected.
5. **Given** an operator who must replace a leaked or expiring secret, **When** they read the document, **Then** it gives the steps to rotate it and which running copies pick up the new value and when.

---

### User Story 4 - A future integrator sees where each cloud integration plugs in (Priority: P2)

A developer who must add the queue, cache, object storage, notification or real-time integration (all deferred to Phase 2) reads one document that lists each integration, the application-facing interface it will sit behind, the place its provider-specific code must live, the local emulator used in development and the checks that stop a provider library from leaking into the application layer. They can start the work without changing any existing business code.

**Why this priority**: It closes `INT-08`. No cloud adapter exists yet, so the value is protecting the design for later; it ranks with the operator story.

**Independent Test**: List the packages referenced by the application and domain layers and confirm none is a cloud or messaging provider library. Take any one Phase 2 integration from the document and trace which interface exists already, which file would be added and which existing files would stay unchanged.

**Acceptance Scenarios**:

1. **Given** the integrations document, **When** a reader looks up each of the five deferred integrations, **Then** each has an entry that names its interface (existing or to be added), where its provider code goes, its development emulator endpoint and its tenant-scoping rule.
2. **Given** the application and domain layers, **When** their package references are listed, **Then** none is a cloud, queue, cache or storage provider library, and the check that proves it is recorded with its result.
3. **Given** the integration that already exists (the payment provider), **When** the document describes the pattern, **Then** it uses that integration as the worked example, pointing to its interface, its adapter, its simulated stand-in and its tests.
4. **Given** the compliance report row for this item, **When** it is read, **Then** it states that the item is satisfied by the absence of provider libraries in the inner layers and by the documented seams, and names which Phase 2 items will add real adapters.

---

### Edge Cases

- A document step works only because of something on the author's machine (an installed tool, a cached package, a leftover environment variable): the clean-machine run in User Story 1 must catch it, so the run is done in a fresh clone with a clean environment and any gap is fixed in the document.
- A README or architecture statement is correct for feature 001 but was overtaken by a later feature (for example a changed setting default or a renamed folder): the reconciliation compares against the current code and settings, not against the older text.
- A report row names a file or test that was later renamed or deleted: the row is corrected, not left pointing at nothing.
- A scan reports a finding: the item is not marked Pass. The finding is removed (and the secret treated as exposed and rotated), or recorded as a reviewed false positive with its reason, and the scan is run again.
- A checklist item's "How to verify" cannot be fully run without a deployed environment (the Phase 3 items): the report says so and does not claim a result it has not seen.
- The documents disagree with `configuration.md` or the checklists: per the project rules, work stops and the disagreement is raised; the documents are not silently adjusted to match.
- Counts drift again later because a feature adds a row: the report's summary counts are checked against its tables as part of this feature, so the starting point is exact.

## Requirements *(mandatory)*

### Functional Requirements

**Scope guard**

- **FR-001**: This feature MUST change documentation and the checklist/report records only. It MUST NOT add or change product code, tests, settings files, database migrations, container definitions or pipeline definitions.
- **FR-002**: Where closing an item would require a non-documentation change, the work MUST stop at that point, record the gap in the report and raise it, instead of making the change here.
- **FR-003**: Every item is closed only when its "How to verify" step from the checklist has been run and passed, and the result is recorded in the compliance report.

**README and architecture docs (`DEL-05`)**

- **FR-010**: The README MUST contain, and be accurate for the current code, these sections: prerequisites, run locally, tests, configuration (one table of every setting with default, rules and secret flag), and project structure.
- **FR-011**: The README MUST be verified on a clean machine (fresh clone, only the documented prerequisites): every documented run and test step works as written.
- **FR-012**: The architecture document MUST contain one diagram of the whole system (layers and their dependency direction, the request path, the data store, the background jobs, the external payment provider, and the deferred seams) and a list of the key decisions, each linking to its decision record.
- **FR-013**: The decision-record index MUST list every decision record, in order, with its title and status, and no record may be missing from it.
- **FR-014**: Every relative link in the README, the architecture document, the decision-record index and the operations documents MUST resolve.
- **FR-015**: Statements in these documents that were overtaken by features 002 to 006 MUST be corrected so that no page contradicts another or the current behaviour.

**Compliance report (`OPS-04`)**

- **FR-020**: The compliance report MUST list every checklist item with `Applies?: Yes`, each with a result, its implementing files or documents and its covering tests or recorded evidence. The set of IDs MUST equal the set in the checklist.
- **FR-021**: The report summary MUST state the counts per status and list the IDs in each, and these MUST match the per-section tables. After this feature the Partial and Pending counts MUST be zero.
- **FR-022**: A row closed by documentation or by a recorded scan (rather than by an automated test) MUST say so and point to the evidence.
- **FR-023**: The report MUST list every checklist item that is not counted (the one marked No, the Phase 2 deferrals and the Phase 3 deferrals) with its reason and the phase that will pick it up, so that counted plus listed equals the full checklist.
- **FR-024**: The report MUST record the verification evidence: commands run, test counts, coverage against its gate, build warnings, scan results, date, and whether each run was local or in the build pipeline.
- **FR-025**: Every file and test named in the report MUST exist, and every named test MUST pass in the recorded run.
- **FR-026**: The checklist's own `Applies?`/`Notes / evidence` records for the four items MUST be updated to point to the report, without changing any requirement text or ID.

**Secrets (`SEC-04`)**

- **FR-030**: A secrets document MUST list every setting that is a secret, taken from the README configuration table, and for each say how it is supplied in a deployed environment (from the environment's secret store through the environment), how to rotate it and what the service does while the old value is still held.
- **FR-031**: The document MUST state that settings files for staging and production contain no secret values, and the report MUST record a check of those files that confirms it.
- **FR-032**: The report MUST record the result of a secret scan of the full repository history and of the built container image, with the scanner and its version, and the scan MUST report no unreviewed finding.
- **FR-033**: The document MUST list the startup checks that refuse to run a deployed environment with a missing or development-only secret, each linked to the test that covers it, and MUST state that a placeholder value is not detected.
- **FR-034**: The document MUST state plainly what is and is not verified without a deployed environment: the contract and the checks are verified now, the live reading from a real secret store is verified when the first environment is created (a Phase 3 item).

**Cloud integrations (`INT-08`)**

- **FR-040**: An integrations document MUST list the five deferred integrations (queue, cache, object storage, notifications, real-time) and, for each, the application-facing interface (existing or to be added), where provider-specific code must live, the local emulator used in development, and its tenant-scoping rule.
- **FR-041**: The document MUST describe the existing payment integration as the worked example of the pattern: interface, provider adapter, simulated stand-in, settings, health reporting and tests.
- **FR-042**: The report MUST record a check, with its result, that the application and domain layers reference no cloud, queue, cache or storage provider library, and name the automated test that keeps it true if one exists.
- **FR-043**: For each deferred integration the document MUST state which existing files stay unchanged when it is added, so the claim "added without reworking existing code" can be checked.

### Key Entities *(include if feature involves data)*

- **Checklist item**: a numbered backend requirement with a level, a trigger, an `Applies?` status and a "How to verify" step. Identified by a stable ID.
- **Compliance report row**: one checklist item's record: result, implementing files, covering tests or evidence, and a note when closed by documentation or a scan.
- **Evidence record**: a dated entry stating a command or scan that was run, its tool and version, its result and whether it ran locally or in the build pipeline.
- **Secret setting**: a configuration setting whose value must never be stored in the repository or the image; has a supply route, a rotation procedure and a startup check.
- **Integration seam**: for one deferred integration, the interface it will sit behind, the place its provider code goes, its development emulator and its tenant-scoping rule.
- **Decision record**: a numbered, dated record of one architectural decision, with its status, listed in the index.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: A new developer on a clean machine runs the service and the full test suite by following the README alone, with zero undocumented steps and zero edits to the instructions needed, measured on the final passing run (gaps found by earlier runs are fixed first). The run is on one machine and profile, and the report says so.
- **SC-002**: 100% of settings the service reads appear in the README configuration table, and 100% of table rows correspond to a setting the service reads.
- **SC-003**: 100% of relative links in the README, architecture document, decision-record index and operations documents resolve.
- **SC-004**: The compliance report lists exactly the 54 items marked Yes, with 54 Pass, 0 Partial and 0 Pending, and counted plus not-counted items equal the full checklist of 65.
- **SC-005**: 100% of files and tests named in the report exist, and 100% of the named tests pass in the recorded run.
- **SC-006**: Repository-history and container-image secret scans each report 0 unreviewed findings, and the settings files for deployed environments hold 0 secret values.
- **SC-007**: 100% of settings marked as secret in the README are listed in the secrets document with a supply route and a rotation step, and no other setting is listed as a secret.
- **SC-008**: The application and domain layers reference 0 cloud, queue, cache or storage provider libraries.
- **SC-009**: For each of the five deferred integrations a reader can name its interface, provider-code location and emulator from the integrations document in under 2 minutes.
- **SC-010**: The change set contains 0 modifications to product code, tests, settings, migrations, container definitions or pipeline definitions.

## Assumptions

- Features 001 to 006 are complete and verified locally; their documents and report rows are the starting point, and only stale or missing parts are changed.
- "Docs only" is read strictly (FR-001): running existing tests, builds and scans is allowed because it changes no tracked file other than documentation.
- No staging or production environment exists yet. `SEC-04` is therefore closed on the evidence available now: the files and image contain no secret value, the scans are clean, the service refuses unsafe secrets at startup, and the supply route is documented. Reading from a real secret store is not exercised and is recorded as verified when the first environment exists (with the Phase 3 deployment items); the report says this in the `SEC-04` row instead of claiming more.
- `INT-08` is closed on the same basis: no cloud adapter exists, so the item holds because the inner layers have no provider libraries and the seams are documented. Phase 2 items will add the adapters.
- The secret store named in the configuration decisions (a managed cloud secrets service) is the target for deployed environments; the document describes the supply contract (values arrive through the environment) so it holds for any store.
- Evidence from the existing build pipeline (the scans it already runs) may be cited, provided the run, its date and its result are recorded; scans are re-run locally where practical.
- The clean-machine check is done with a fresh clone and a clean environment on one operating system (Windows 11 with Docker); other systems are out of scope.
- The frontend applications and the frontend checklist (`WEB-` items) are out of scope; they begin with feature 008.
- Phase 2 and Phase 3 items stay deferred and are not implemented or closed here; this feature only documents their seams and lists them as not counted.
