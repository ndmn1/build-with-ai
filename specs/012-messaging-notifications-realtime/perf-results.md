# Performance result for SC-1203 and SC-1205 (T065, run for T075)

Run locally on 2026-12-06: `dotnet test tests/Acme.Ticketing.IntegrationTests -c Release --filter "FullyQualifiedName~NotificationPerformanceTests"` (Memory transport, PostgreSQL and Mailpit containers, same machine for the test and the hosts). Two runs, both green; figures of the second run in brackets.

## Request path, notifications on and the provider down (SC-1203, at most 10 % slower)

Four service hosts side by side on one database, two with everything off and two with events and notifications on and the SMTP provider cut by a fault proxy. 250 rounds per host (30 warm-up rounds not counted); each round places an order, pays it and checks in one ticket. The order of the hosts rotates every round.

| Call | Off p95 | On p95 | Ratio |
|---|---|---|---|
| Purchase | 27.2 ms (28.6 ms) | 24.4 ms (26.0 ms) | 0.89 (0.91) |
| Payment | 42.5 ms (42.5 ms) | 41.3 ms (43.1 ms) | 0.97 (1.01) |
| Check-in | 16.7 ms (16.1 ms) | 16.3 ms (16.3 ms) | 0.97 (1.01) |

The request path adds no measurable cost: every ratio is within noise of 1.0 and far under the 1.10 limit. The background relay, consumer and dispatcher (polling every 100 ms, failing against the cut provider) run in the same process and did not slow the requests either.

Method note: a first version of the test compared one off host with one on host in a fixed order and measured purchase p95 at 1.3 to 1.65 times. A control (a second off host) showed the same gap, so it was an artifact: a host's latency drifts by about 4 ms (median) per position among hosts started in one process, whatever its settings. The test now gives each setting two positions (off, on, on, off) and rotates the order each round; with that, no request-path cost shows. No product change was needed.

## Payment to message in Mailpit (SC-1205, 99 % within 1 minute)

60 sequential payments with the provider healthy; the time from the payment response to the message being listed by Mailpit (polled every 25 ms):

- p50 166 ms (167 ms), p99 482 ms (442 ms), maximum 482 ms (442 ms). Well inside the one-minute target. The figure includes the relay poll (100 ms in the test), the consumer, the dispatcher poll (100 ms in the test) and the SMTP delivery.
