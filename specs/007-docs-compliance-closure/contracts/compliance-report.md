# Contract: `docs/compliance-report.md` after this feature

## Structure

1. **Header**: last updated date and feature; one sentence that all 54 `Yes` items pass; the status
   vocabulary (Pass, Partial, Pending).
2. **Summary table**: Pass 54 (every ID listed), Partial 0, Pending 0.
3. **Not counted** (new table, 11 rows): `API-16` (No: code-first API), `INT-02`, `INT-04`, `INT-05`,
   `INT-06`, `INT-07`, `SEC-03` (Phase 2) and `TST-06`, `OPS-01`, `OPS-02`, `OPS-03` (Phase 3), each with
   its reason and the phase that picks it up. Counted + not counted = 65.
4. **Evidence runs** (replaces the per-feature "verified locally" paragraph): one table of the runs of
   this feature (columns of the Evidence record in `data-model.md`): restore (locked), format, build
   (warnings), unit / architecture / integration test counts, coverage against the 80 % gate, the
   history scan, the image scan, the settings-file check, the package-reference check, the ID diff, the
   link check, the fresh-clone README run. Earlier features' verification tables stay as history.
5. **Per-section tables** (existing): one row per item. The four rows closed here carry a basis note.
6. **Known gaps and follow-ups** (new, short list): see below.

## The four rows

| Item | Basis note (first sentence of the evidence cell) | Limit stated in the row |
|---|---|---|
| DEL-05 | README steps proven from a fresh clone and every setting, link and structure entry reconciled | Same machine and profile, not a second machine (R99) |
| OPS-04 | The ID set of this report equals the checklist's `Yes` set, checked by a diff | Self-referential: the row names the diff, not itself as test |
| SEC-04 | Closed by documentation and recorded scans, not by an automated test | The live read from a real secret store is verified when the first environment exists (Phase 3) |
| INT-08 | Closed by the absence of provider libraries in Domain and Application and the documented seams | No test yet fails on a cloud library reference in Application (R104) |

## Known gaps and follow-ups (to list, not to do here)

Each is a non-docs change found while closing the items (FR-002):

1. Add an image secret scan to the `image` job of `ci.yml` (R100).
2. Add an architecture test that Application and Domain reference no cloud, queue, cache or storage
   library, following the Polly test (R104); do it with the first Phase 2 adapter.
3. Detect placeholder secret values at startup, if wanted (R103).
4. Add a link and settings-table check to CI (R98), if wanted.

## Rules

- No row names a path or test that does not exist; a task checks every one (FR-025).
- No requirement text of the checklist is quoted differently from the checklist.
- Dates are absolute (2026-12-05 or the day of the run).
