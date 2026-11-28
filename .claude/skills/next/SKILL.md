---
name: next
description: Work out which Spec Kit stage the project is at and which /speckit-* command to run next. Use when the user types /next, or asks "what's next", "where am I", or "which speckit command should I run".
argument-hint: "Optional feature number or folder, e.g. 002"
user-invocable: true
---

## User Input

```text
$ARGUMENTS
```

## Goal

Tell the user which Spec Kit stage they are at and the exact next command. This skill only reports:
do not run any `/speckit-*` command, edit files or commit.

## Steps

1. **Constitution.** Read `.specify/memory/constitution.md`. If it still contains template
   placeholders such as `[PROJECT_NAME]` or `[PRINCIPLE_1_NAME]`, the next command is
   `/speckit-constitution`. Stop there.

2. **Pick the feature.** If the user input names a feature (e.g. `002`), use the matching
   `specs/NNN-*` folder. Otherwise use `.specify/feature.json` if it exists and points to a feature;
   else use the highest-numbered folder in `specs/`. If `specs/` has no feature folders, the next
   command is `/speckit-specify` for feature 001 (see the roadmap in CLAUDE.md).

3. **Find the stage** from that folder, checking from top to bottom and stopping at the first match:

   | Condition | Next command |
   |---|---|
   | No `spec.md` | `/speckit-specify` |
   | `spec.md` contains `[NEEDS CLARIFICATION` | `/speckit-clarify` |
   | No `plan.md` | `/speckit-plan` (`/speckit-clarify` first if the spec has no `## Clarifications` section) |
   | No `tasks.md` | `/speckit-tasks` |
   | `tasks.md` has no `- [x]` / `- [X]` boxes | `/speckit-analyze`, then `/speckit-implement` |
   | `tasks.md` has unchecked `- [ ]` boxes | `/speckit-implement` (report how many are done / left) |
   | Every box checked | `/speckit-converge`. If the last converge reported "Converged", the feature is done: next is `/speckit-specify` for the next feature in the CLAUDE.md roadmap |

4. **Git state.** Run `git status --short` and `git log --oneline -5`. If there are uncommitted
   changes, say the user should review and commit them before the next step, and suggest a
   commit message that follows the format in CLAUDE.md.

5. **Session hint.** Recommend a fresh session (or `/clear`) before `/speckit-specify` for a new
   feature, before `/speckit-analyze`, and before `/speckit-implement`. Don't recommend one
   between specify, clarify, plan and tasks.

## Output

Keep it short:

```
Feature:  <NNN-name> (or "none yet")
Stage:    <what is done>
Progress: <tasks done/total, if tasks.md exists>
Git:      <clean | N uncommitted files: commit first>

Next: /speckit-<command> <suggested argument text, if useful>
Tip:  <fresh-session hint, if one applies>
```

For `/speckit-specify` on a new feature, include a suggested description drawn from the CLAUDE.md
roadmap row and the matching `A02` resources and checklist scope.
