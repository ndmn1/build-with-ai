# Contract: Operations tool `ticketing-ops`

Covers the operator part of FR-1206 and FR-1209 (clarification of 2026-12-06: a command-line tool, documented in the
operations docs, no new API endpoint). Project `backend/src/Acme.Ticketing.Operations`, a console application that references
Application and Infrastructure and that nothing references.

## Behavior

- Built into the solution; the container image carries it under `/app/ops/` so `docker run --entrypoint
  /app/ops/ticketing-ops <image> …` works on the chiseled image (no shell needed).
- Reads the database connection from the same `Database` settings and secret path as the service. It needs no broker, SMTP or
  Redis setting.
- Builds the service providers and **never starts a host**: no hosted service, migration, job or worker runs from it.
- Reads across organizers on purpose (the operator's job). Every command prints the organizer id next to each row and logs
  one line per write with the operator's OS user name and the command, with no payload and no contact detail.
- Exit code 0 on success, 1 on a usage or validation error, 2 when the database cannot be reached, 3 when nothing matched a
  `show`, `replay` or `remove` target.
- All output is plain text, one row per line; `--json` prints the same rows as JSON.

## Commands

| Command | Effect |
|---|---|
| `events dead list [--tenant <id>] [--consumer <name>] [--type <type>] [--limit <n>]` | newest first; default limit 50, maximum 1 000; columns: id, tenant, consumer, type, message id, attempts, dead at, reason, replay state |
| `events dead show <id>` | one row and the outbox payload (identifiers and counts only) |
| `events dead replay <id>` / `--all [--tenant <id>] [--consumer <name>]` | sets `replay_requested_at` on rows not already replayed; prints how many; the running service republishes them to that consumer alone within a few seconds and sets `replayed_at` |
| `events dead remove <id>` / `--older-than <days>` | deletes the dead-event row (and lets the purge job remove its outbox row); refuses rows with a pending replay |
| `events outbox stats` | unpublished count, oldest age, published count in retention; the same figures as the metrics |

`replay --all` asks for confirmation unless `--yes` is given, and refuses to run without at least one of `--tenant` or
`--consumer` when more than 100 rows would match.

## Tests

Integration tests run the command classes (not a process) against the test database: list filters, replay marks and the relay
republishes once and only to the target consumer, replay is not repeated for a replayed row, remove refuses a pending replay,
no host is started, a tenant filter reads only that tenant, and no output line contains a name, email, phone or ticket code. An
architecture test pins the project's dependencies.
