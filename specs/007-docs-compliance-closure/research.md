# Research: Documentation and Compliance Closure

Decisions continue the numbering of feature 006 (R82–R96). Facts below were read from the repository on
2026-12-05; tasks re-check any fact before a document states it.

## R97 — Where the new documents live

**Decision**: `docs/operations/secrets.md` (operators) and `docs/integrations.md` (developers).
`docs/architecture.md` links to `integrations.md` from "Phase 2 seams" and keeps its short prose.
**Rationale**: `docs/operations/` already holds `jobs.md` and `organizers.md`, both written for the
person running the service. A second table of seams inside `architecture.md` would drift from the first.
**Alternatives**: put both in `architecture.md` (one file, but 400 lines already and mixed audiences);
a new `docs/secrets.md` at top level (loses the operations grouping).

## R98 — How the README and architecture are reconciled with the code

**Decision**: compare by reading, with throwaway scripts kept in the scratchpad, never in the
repository. Three comparisons:
1. *Settings*: every `*Options` class in `Application` and `Infrastructure` and every key in
   `appsettings.json` / `appsettings.Development.json` against the README "Configuration" tables
   (README currently has the main table, a jobs table and a check-in section). Both directions: a
   setting missing from the README, and a README row with no setting.
2. *Structure*: README "Project structure" against `backend/src`, `backend/tests`, `docs/`, `.github/`.
3. *Links*: every relative Markdown link in README, `docs/**/*.md` resolves to a file and, for
   `#anchors`, to a heading.
**Rationale**: FR-014, FR-015, SC-002, SC-003 are checks over text and code; a script is the cheapest
reliable way and adding it to the repository would break "docs only".
**Alternatives**: a link-checker or table-vs-options test in CI (right long term, but a code/pipeline
change: listed as a follow-up in the report, not done here).

## R99 — Clean-machine verification of the README

**Decision**: `git clone` the working tree into a new empty directory, run the README *Prerequisites*,
*Getting started* and *Build, test and checks* steps verbatim from there, with user secrets and
environment unset for the service so only documented steps supply values. Record commands, results and
date. Gaps found are fixed in the README and the run is repeated.
**Rationale**: FR-011 and the checklist's *How to verify* ("README steps work on a clean machine").
**Limit, stated in the report**: same physical machine and same user profile, so a tool or credential
cached outside the repository could still hide a gap. A second machine is out of scope (spec
assumption); the report says "fresh clone, clean environment", not "clean machine".
**Alternatives**: a clean VM or container (stronger, much more setup for a Windows-specific stack).

## R100 — Secret scans: repository, history and image

**Decision**: *Repository and history*: run the scanner image CI uses, pinned by tag and digest
(`zricethezav/gitleaks:v8.30.1@sha256:c00b6bd0…`), in `git` mode over the full history (as in
`ci.yml` job `security`). *Image*: build the image as CI does, export its filesystem
(`docker create` + `docker export`, or `docker save` and unpack) into an empty scratch directory outside
the repository, and run the same scanner image in `dir` (no-git) mode over it. Record scanner,
version, command, date and result in the report.
**Finding**: CI runs the history scan but its `image` job only builds the image and checks the user is
non-root; it has no image scan. SEC-04's *How to verify* names both scans.
**Consequence**: the image scan is recorded as local evidence. Adding it to the pipeline is not
docs-only, so per FR-002 the report lists it as a follow-up ("add an image scan step to the `image`
job") and does not claim the pipeline enforces it.
**Rationale**: reuse of the pinned scanner keeps results comparable with CI.
**Alternatives**: a different image scanner such as Trivy (adds a tool); scanning only the Dockerfile
(misses what the build copies in).

## R101 — Settings files for deployed environments

**Fact**: the repository has `appsettings.json` and `appsettings.Development.json` only. There is no
Staging or Production file; deployed environments take their values from the environment. `.env.example`
holds a placeholder compose password (`change-me`) and an empty `Payments__ApiKey`, and `.env` is
git-ignored.
**Decision**: the check for FR-031 reads `appsettings.json` and `appsettings.Development.json` and
states that no `appsettings.Staging.json` / `appsettings.Production.json` exists, so base settings are
what a deployed environment starts from. Pass criteria: no key whose name suggests a secret
(`Password`, `Secret`, `Key`, `Token`, `ConnectionString`) has a non-empty value, other than values
already known to be non-secret (`ValidAudiences`, claim names). `.env.example` is covered by the
history scan and described in the document as local-only (the compose database password is not a
setting the service reads).
**Alternatives**: none needed.

## R102 — Which settings are secrets, and how a deployed environment supplies them

**Fact**: the README marks exactly three settings as secret: `Database:ConnectionString`,
`Authentication:Schemes:Bearer:SigningKeys` and `Payments:ApiKey`.
**Decision**: `secrets.md` lists those three and no others. Supply route for deployed environments:
the platform's secret store populates environment variables for the service
(`Database__ConnectionString`, `Payments__ApiKey`), using the `__` mapping the README already
documents. `SigningKeys` is *development only*: startup refuses it in any environment other than
Development and Testing, because a deployed environment validates tokens against the identity
provider's published keys. The document therefore lists it as "never present when deployed".
**Rationale**: this meets the checklist requirement (secrets come from the store; no secret in a
config file) without code. It is the interpretation recorded in the plan's Complexity Tracking; the
constitution names AWS Secrets Manager and the document names it as the target store while describing a
contract that holds for any store.
**Rotation** (to be confirmed by reading the code in the first task): options are bound once at
startup, so a new value reaches a running copy only after the copy restarts. If the code binds with
reload, the document says that instead. Rolling restart is the documented step either way.
**Alternatives**: add an in-process secrets-manager configuration provider (code change, out of scope).

## R103 — Startup checks to cite, and a wording fix in the spec

**Fact** (from `StartupValidationTests` and `DatabaseOptions`): startup fails naming the key when
`Database:ConnectionString` is empty; when `Payments:ApiKey` is empty with the `Http` provider in any
environment (and in Staging/Production when the provider is empty or `Simulated`); when
`SigningKeys` are present in Production or Staging; when metadata is plain HTTP in Production; and when
migrations would auto-apply in Production. The code contains no check for placeholder values such as
`change-me`.
**Decision**: the document lists only these, each linked to its test, and says plainly that a
placeholder value is not detected. FR-033 and acceptance scenario 4 of story 3 in the spec said
"missing, placeholder or development-only", so they are narrowed to "missing or development-only" and
the limit goes in the document. Detecting placeholders would be a code change (a follow-up, listed in
the report).
**Alternatives**: leave the spec as is and claim the check (would be a false statement).

## R104 — Evidence for `INT-08`

**Fact**: `Acme.Ticketing.Application` references only the Domain project, `Microsoft.Extensions.DependencyInjection.Abstractions`,
`Riok.Mapperly` and `Microsoft.Extensions.Options.ConfigurationExtensions`; Domain references no
package. `Directory.Packages.props` lists no cloud, queue, cache or storage library. Existing
architecture tests: `Domain_assembly_references_no_package_or_other_layer` (Domain), and
`Application_depends_only_on_domain`, which forbids Infrastructure, Api, EF Core, ASP.NET Core and Npgsql
— not cloud libraries by name. `Polly_and_http_resilience_are_referenced_only_from_infrastructure`
shows the pattern a cloud-library test would follow.
**Decision**: the report row cites (a) `dotnet list package` for Domain and Application, run and
recorded, (b) the Domain test, and (c) the `Directory.Packages.props` check. It states the gap: no
test fails if someone adds, say, an AWS SDK reference to Application. Adding that test is the first
task of the first Phase 2 adapter feature; it is not added here (FR-001).
**Rationale**: the *How to verify* step ("Application project has no cloud SDK reference") passes today;
the report must not imply an automated guard exists beyond (b).
**Alternatives**: add the architecture test now (a test change, out of scope).

## R105 — The worked example

**Decision**: the payment gateway, as already reported under `INT-03`: `IPaymentGateway`
(Application/Abstractions), `HttpPaymentGateway` and `SimulatedPaymentGateway` (Infrastructure),
`PaymentsOptions`, `PaymentProviderHealthCheck`, tests `HttpPaymentGatewayTests` with
`FakePaymentProviderServer`, ADR 0019. `integrations.md` points to those files instead of copying code,
and tasks verify each named path exists.

## R106 — Content of the five seam entries

**Decision**: one table plus a short subsection per integration, taken from `docs/architecture.md`
"Phase 2 seams", the feature 004–006 plans and `configuration.md` (Effective Answers `B02`, `B04`–`B07`,
`I03`, `B08`):

| Integration | Interface | Provider code | Development emulator | Tenant rule |
|---|---|---|---|---|
| Queue (`INT-02`, RabbitMQ) | to add: message publisher in `Application/Abstractions` | `Infrastructure/Messaging/` | RabbitMQ container in Compose | message carries tenant and correlation ID; consumer sets tenant scope per message |
| Cache (`INT-04`, memory + Redis) | decorators of existing reads (`IOrganizerDirectory`, venue and ticket type reads, `IIdempotencyStore`) | `Infrastructure/Caching/` | Redis container in Compose | every key starts with the tenant ID |
| Object storage (`INT-05`, S3-compatible / MinIO) | to add: file storage | `Infrastructure/Storage/` | MinIO container | path starts with the tenant ID |
| Notifications (`INT-06`, email + SMS) | to add: notification sender | `Infrastructure/Notifications/` | local capture sink (not a cloud account) | recipient data masked in logs; send is tenant-scoped |
| Real-time (`INT-07`, SignalR) | to add: real-time notifier | `Infrastructure/Realtime/` | in-process hub | groups are tenant-scoped |

Names and folders marked "to add" are proposals; the document labels them as such and tasks check each
against `configuration.md` before they are written. For each row the document also lists the existing
files that stay unchanged (FR-043): Domain, existing use cases, controllers.
**Alternatives**: omit proposed names (less useful to the integrator).

## R107 — Reconciling the report counts

**Decision**: counts come from the checklist, not from the report. `Applies?: Yes` = 54 (50 Pass + the
four closed here). Not counted = 11: `API-16` (No), `INT-02`, `INT-04`, `INT-05`, `INT-06`, `INT-07`,
`SEC-03` (Phase 2), `TST-06`, `OPS-01`, `OPS-02`, `OPS-03` (Phase 3); 54 + 11 = 65. A task extracts the
IDs from both files and diffs them, so the sets match exactly (SC-004).
**Rationale**: the report's summary has been edited by hand six times; the diff makes it exact.

## R108 — Showing how a row was closed

**Decision**: the status vocabulary stays Pass / Partial / Pending; no new status. Rows closed by a
scan or by documents (`SEC-04`, `INT-08`, `DEL-05`, `OPS-04`) add a first sentence in the evidence cell:
"Closed by documentation and a recorded scan, not by an automated test" or similar, followed by the
limit (R100, R102, R104). `OPS-04` is self-referential: its row says the report's own check is the
ID diff of R107. The report's old "Evidence" paragraph, which lists per-feature "verified locally" notes,
is replaced by a table of runs (command, result, local or pipeline, date).
**Alternatives**: a new status "Pass (documented)" (changes the report's vocabulary and every summary
count).

## R109 — Checklist file edits

**Decision**: only the `Notes / evidence` line of the four items changes, to a link to the report row.
`Applies?`, requirement text, example and IDs are untouched (FR-026). Done last, after the report.

## R110 — No ADR, no constitution change

**Decision**: no new ADR: nothing here changes the design, and the interpretations (R102, R104) are in
the plan and the report. The ADR index gets a corrected intro (it lists research up to feature 003 only)
and a completeness check of rows against files. The constitution is unchanged: no source of truth
disagrees with it.

## R111 — Commit shape

**Decision**: one commit for the whole feature after review (docs only, one unit of work), titled
`docs: close DEL-05, OPS-04, SEC-04 and INT-08` in the CLAUDE.md format, with the spec, plan, research,
contracts, quickstart and tasks files included.
