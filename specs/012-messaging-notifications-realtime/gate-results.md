# Gate results (T108, T109)

Date 2026-12-07, local machine (Windows 11, Docker Desktop).

| Gate | Result |
|---|---|
| Unit tests | 1227 passed |
| Architecture tests | 20 passed |
| Integration, default | 1607 passed |
| Integration, `ACME_TEST_MESSAGING=memory` | 1607 passed |
| Integration, `ACME_TEST_MESSAGING=rabbit` | 1607 passed |
| Integration, `ACME_TEST_MESSAGING=unreachable` | 1607 passed |
| Integration, `ACME_TEST_CACHE=redis` and `unreachable` with messaging | passed |
| Coverage Domain + Application | 95 % lines, 85.4 % branches (gate 80 %) |
| Format, build | clean, 0 warnings |
| Migration model check | no pending changes |
| Image | built, 77.9 MB, `/app/ops/ticketing-ops` and `templates/` present |
| Messaging secret scan (CI grep step, local) | clean |
| gitleaks, trivy | not installed locally; run in CI |

Flakes found and fixed on the way: a retry-delay race in `MemoryMessageBusTests`; `LoggingTests`, `LiveDeliveryTests` and
`LiveBackplaneTests` read process-wide or database-wide state shared with other tests and are now scoped to their own host,
order and events.
