# Soak result for SC-1201 (T041, run for T054)

Run locally on 2026-12-06: `dotnet test tests/Acme.Ticketing.IntegrationTests -c Release --filter "FullyQualifiedName~EventsSoakTests"` (RabbitMQ transport, real containers).

- 1 000 successful changes (placements, payments, cancellations, refunds, expiries by the job, check-in admits, event updates), plus 55 refused attempts (over-capacity purchase, stale update, unknown ticket code, pay after cancel) in 86 s.
- Workers (relay and consumers) stopped 22 times and started 23 times at random, with changes made while they were down; the API copy was restarted 8 times.
- 1 000 events recorded: exactly one per successful change, none for a refused attempt (compared per type and subject).
- All 1 000 reached the recording consumer and have one `consumed_messages` row each; 1 redelivered call after a restart, effect once. No dead events.
- No lost or duplicated event, so no fix was needed.
- Noted: the development seeder records its own sample events at every host start while messaging is on (110 extra rows in this run). The test ignores them by event id. This is the known T074 concern.

Reproduce with fewer changes: set `ACME_SOAK_CHANGES`.
