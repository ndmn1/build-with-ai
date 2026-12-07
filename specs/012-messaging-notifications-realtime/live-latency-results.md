# Live update latency (SC-1206, T084, run for T089)

Run locally on 2026-12-06: `dotnet test tests/Acme.Ticketing.IntegrationTests -c Release --filter "FullyQualifiedName~LiveLatencyTests"` (PostgreSQL, RabbitMQ and Redis containers; two copies of the service in one process on one database; the change is made through copy A, the subscriber is a SignalR client on copy B; RabbitMQ between the outbox relay and the consumer, the Redis backplane between the copies).

Method: 80 rounds (5 warm-up rounds not counted). Each round places an order, pays it, then admits its ticket. The clock starts when the response of the paying or admitting call has been read (the change is committed by then) and stops when the subscriber's handler runs (a value below zero, where the update beat the response, counts as 0). Settings: outbox poll 100 ms, coalescing window 250 ms (`Live:MaxUpdatesPerSecondPerSubscriber` 4), send timeout 1 s.

| Update | p50 | p95 | Max | Target |
|---|---|---|---|---|
| Paid order (`orders`) | 277 ms | 366 ms | 381 ms | p95 within 3 s |
| Admitted ticket (`check-ins`) | 297 ms | 317 ms | 328 ms | p95 within 3 s |

Both are about a tenth of the target. Of the roughly 300 ms, 250 ms is the deliberate coalescing window (a trailing window per key), the rest is the relay poll, the broker hop, the consumer step and the backplane. No delay needed fixing at its cause. The shipped outbox poll default is 500 ms, so expect up to 400 ms more than these figures (still under 1 s at p95).
