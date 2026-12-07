# 0029. An operations tool for dead events

- Status: Accepted
- Date: 2026-12-06
- Feature: 012-messaging-notifications-realtime
- Related: R119, R120; INT-02, SEC-06, OBS-04, OPS-01; FR-1206, FR-1209; SC-1202

## Context

An event that fails every attempt becomes a dead event. Someone must be able to look at it, fix the cause, and replay it to the consumer
that failed, across organizers, without adding an API that exposes other organizers' data and without giving every operator broker credentials.

## Decision

- **A console tool, not an endpoint.** `Acme.Ticketing.Operations` (assembly `ticketing-ops`) references Application and Infrastructure only, and
  no project under `src` references it (architecture test; test projects may). The image carries it under `/app/ops/` with a native launcher so it
  runs on the chiseled image without a shell.
- **Database only.** It reads the same `Database` settings and secret path as the service and needs no broker, SMTP or Redis setting. It builds
  the service providers and **never starts a host**: no worker, migration or job runs from it.
- **Commands.** `events dead list|show|replay|remove` and `events outbox stats`, with filters by tenant, consumer and type; plain text or `--json`;
  exit codes 0, 1 (usage), 2 (database unreachable), 3 (nothing matched).
- **Replay goes through the service.** `replay` sets `replay_requested_at`; the relay of any running copy notices it, republishes the stored
  payload aimed at that consumer alone and sets `replayed_at`. Broker credentials stay in the service, it works for both transports, and a replayed
  row is never replayed twice. `replay --all` asks for confirmation and refuses a wide match without `--tenant` or `--consumer`.
- **Cross-organizer reads are the purpose** and are an operator action: every row shows its organizer ID, every write logs the operator's OS user and
  the command with no payload and no contact detail, and no output line contains a name, email, phone or ticket code.
- **Dead events keep no copy of the payload.** The outbox row stays and the purge job never removes one that has a dead-event row.

## Alternatives considered

- **An admin API endpoint.** Excluded by the clarification of 2026-12-06 and a new cross-organizer surface.
- **Reading the broker's dead-letter queue through its management API.** Couples the tool to the broker and misses the Memory provider.
- **Replaying from the tool directly.** Needs broker secrets on every operator machine.
- **A copy of the payload in the dead-event row.** A second place for data, and drift from the outbox.

## Consequences

- Operators have one documented way to inspect and replay (`docs/operations/messaging.md`); the runbook lines for `OPS-01` use it.
- The tool is a second composition of the same layers, so it must register what the context's interceptors need (`ICurrentUser`,
  `ICorrelationContext`, `ITenantContext`); its tests run the command classes against the test database.

## Residual risks

- The tool reads across organizers by design; access to it is access to the database credentials, which is already the operator's trust boundary.
- A replay can fail again for the same cause and return to dead events; the operator fixes the cause first (documented).
