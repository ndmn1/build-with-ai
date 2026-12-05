# Data Model: Documentation and Compliance Closure

No database, schema or API data changes. The "data" of this feature is the set of records the documents
and the report hold. Each is a table row or section, not code.

## Checklist item (existing, read-only except one line)

| Field | Source | Rule |
|---|---|---|
| ID | `backend-scaffold-checklist.md` heading | Stable; never edited (FR-026) |
| Applies? | checklist | `Yes` for the 54 counted items |
| How to verify | checklist | The step this feature runs for the four items (FR-003) |
| Notes / evidence | checklist | Edited for `DEL-05`, `OPS-04`, `SEC-04`, `INT-08` only: a link to the report row |

## Compliance report row (edited)

| Field | Rule |
|---|---|
| Item (ID + short title) | One row per `Applies?: Yes` item; the ID set equals the checklist's set (FR-020) |
| Status | `Pass`, `Partial` or `Pending`; after this feature 54 `Pass` (FR-021) |
| Implementing files | Paths that exist (FR-025); documents count as files |
| Covering tests / evidence | Named test classes that exist and pass, or a recorded run (FR-025) |
| Basis note | First sentence of the evidence cell when closed by documentation or a scan (FR-022, R108) |

State: `Pending` → `Partial` → `Pass`. This feature moves four rows to `Pass`; no row moves backwards.

## Evidence record (new table in the report)

| Field | Rule |
|---|---|
| Check | Command or scan, e.g. "gitleaks, full history" |
| Tool and version | Pinned (scanner by tag and digest, `dotnet` SDK version) |
| Result | Counts or "0 findings" |
| Where run | `local` or `pipeline` (FR-024) |
| Date | ISO date |

## Secret setting (in `secrets.md`)

| Field | Rule |
|---|---|
| Setting key | From the README table: `Database:ConnectionString`, `Authentication:Schemes:Bearer:SigningKeys`, `Payments:ApiKey` (R102) |
| Environment variable | `Database__ConnectionString`, none for `SigningKeys`, `Payments__ApiKey` |
| Deployed supply | Platform secret store → environment variable; `SigningKeys` never present when deployed |
| Startup check | Message names the key; linked test class (R103) |
| Rotation | Replace in the store, restart each copy (confirmed against the code in the first task) |

## Integration seam (in `integrations.md`)

| Field | Rule |
|---|---|
| Integration | Queue, cache, object storage, notifications, real-time |
| Checklist item and decision | `INT-02`/`B02`, `INT-04`/`B04`, `INT-05`/`B05`, `INT-06`/`B06`, `INT-07`/`B07` |
| Interface | Existing name or "to add" (labelled as a proposal) |
| Provider code location | A folder in Infrastructure |
| Development emulator | Taken from `configuration.md` Effective Answers |
| Tenant rule | What carries the tenant ID (key, path, message, group) |
| Stays unchanged | Domain, existing use cases, controllers (FR-043) |

## Decision record index (edited)

| Field | Rule |
|---|---|
| Number, title, status | One row per file in `docs/adr/`; 0001–0023 present (FR-013) |
| Intro | Lists the feature research files that hold the decisions up to feature 006 |
