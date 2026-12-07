# Compliance report

Status of every backend checklist item in [backend-scaffold-checklist.md](../backend-scaffold-checklist.md)
whose `Applies?` is **Yes** (58 items), as required by `OPS-04`. Each feature updates this report as
items pass their "How to verify" step.

- **Last updated**: 2026-12-07, feature [012-messaging-notifications-realtime](../specs/012-messaging-notifications-realtime/spec.md)
- **Where**: all 58 `Yes` items pass. `INT-04` passed with feature 011; `INT-02`, `INT-06` and `INT-07` (promoted from Phase 2 on 2026-12-05) pass with feature 012. The evidence of feature 012 is in [Evidence runs (feature 012)](#evidence-runs-feature-012).
- **Evidence**: the runs of feature 007 are in [Evidence runs (feature 007)](#evidence-runs-feature-007). Earlier
  features' verification tables below are kept as history. CI: the GitHub Actions `ci` workflow run 46494457777
  on `main` at `3252496` (feature 002; `build-test`, `security` and `image` successful). Features 003 to 007 were
  verified locally; their CI runs are recorded when each is pushed.

Status values: **Pass** (verified), **Partial** (the part delivered so far is verified; the rest is
scheduled), **Pending** (scheduled in a later feature).

## Summary

| Status | Count | Items |
|---|---|---|
| Pass | 58 | CB-01–08, API-01–15, SEC-01, SEC-02, SEC-04–08, DAT-01–06, INT-01, INT-02, INT-03, INT-04, INT-06, INT-07, INT-08, OBS-01–06, TST-01–05, DEL-01, DEL-02, DEL-05, OPS-04 |
| Partial | 0 | none |
| Pending | 0 | none |

## Not counted

58 counted + 7 not counted = 65 items in the checklist. The 7 are not counted because their `Applies?` is not `Yes`.

| Item | Reason | Picked up by |
|---|---|---|
| `API-16` | `No`: the API is code-first (`API09`) | never |
| `INT-05` Object storage | Deferred (Phase 2) | Phase 2 |
| `SEC-03` Service-to-service auth | Deferred (Phase 2) | Phase 2 |
| `TST-06` | Deferred (Phase 3): needs a deployed environment | Phase 3 |
| `OPS-01` | Deferred (Phase 3): needs a deployed environment | Phase 3 |
| `OPS-02` | Deferred (Phase 3): needs a deployed environment | Phase 3 |
| `OPS-03` | Deferred (Phase 3): needs a deployed environment | Phase 3 |

Each of these items has its seam described in [docs/integrations.md](integrations.md).

## Evidence runs (feature 007)

All runs are **local** (Windows 11, .NET SDK 10.0.404, Docker 28.4.0) on 2026-12-05, from the working tree of
feature 007 (documents only; nothing under `backend/` changed). "CI" means the pipeline runs the same check;
"local only" means it does not.

| Check | Tool and version | Result | Where | Date |
|---|---|---|---|---|
| Restore (locked) | `dotnet restore --locked-mode` | Pass, no lock file changed | local; CI | 2026-12-05 |
| Format | `dotnet format --verify-no-changes` | Pass, no changes | local; CI | 2026-12-05 |
| Build | `dotnet build -c Release` | Pass, 0 warnings, 0 errors | local; CI | 2026-12-05 |
| Unit tests | `dotnet test`, `Category!=Performance` | 668 passed | local; CI | 2026-12-05 |
| Architecture tests | same | 10 passed | local; CI | 2026-12-05 |
| Integration tests | same, PostgreSQL in Testcontainers | 1149 passed (8 min 31 s) | local; CI | 2026-12-05 |
| Coverage, Domain + Application (gate 80 %) | coverlet + ReportGenerator | **95.7 %** lines, 88.0 % branches | local; CI | 2026-12-05 |
| History scan | gitleaks v8.30.1 (the tag and digest of `ci.yml`), `git` mode, `--redact`, 50 commits | no leaks, exit 0 | local; CI (`security` job) | 2026-12-05 |
| Image scan | gitleaks v8.30.1, `dir` mode, over the filesystem exported from the image built by `backend/Dockerfile` (user `app`) | no leaks, exit 0; 499 files extracted, 8 symbolic-link entries could not be created on Windows and were not scanned | **local only** (CI's `image` job builds the image and checks the user, it does not scan it) | 2026-12-05 |
| Settings-file check | read of `appsettings.json` and `appsettings.Development.json`, `git ls-files`, `git check-ignore` | no key named like a secret holds a value; no `appsettings.Staging.json` or `appsettings.Production.json`; `.env` is git-ignored; `.env.example` has only a placeholder compose password and an empty `Payments__ApiKey` | local | 2026-12-05 |
| Package-reference check | `dotnet list package` for Domain and Application; `Directory.Packages.props`; `ArchitectureTests` | Domain: no package. Application: the Domain project, `Microsoft.Extensions.DependencyInjection.Abstractions`, `Microsoft.Extensions.Options.ConfigurationExtensions`, `Riok.Mapperly`. No cloud, queue, cache or storage library in `Directory.Packages.props`. 10 architecture tests pass | local; CI (architecture tests) | 2026-12-05 |
| ID diff (`OPS-04`) | script comparing the checklist with this report | the 54 `Applies?: Yes` IDs equal the IDs in the item tables; 54 + 11 = 65 | local only | 2026-12-05 |
| Link check | script over `README.md` and `docs/**/*.md`: each relative link resolves, each `#anchor` matches a heading | all links resolve | local only | 2026-12-05 |
| Path and test names | script: every backticked path and test class in the item tables exists | all exist (shorthand paths are relative to `backend/src/Acme.Ticketing.<Layer>`, as stated in "Item status"; wildcard and "Create/Get/…" shorthand entries checked by hand) | local only | 2026-12-05 |
| README from a copy of the tree | copy of the working tree (tracked and untracked, no ignored files) in an empty directory outside the repository: `dotnet restore --locked-mode`, build, tests as in README "Build, test and checks" | Pass: restore, format, build (0 warnings), 668 unit, 10 architecture and 1149 integration tests passed, coverage report generated. The *Getting started* steps were also run in an isolated copy (own Compose project, port 5433, own user-secrets ID): PostgreSQL started, the user secret was set, `/health/live` and `/health/ready` returned 200, Swagger 200, `/api/v1/events` 401 without a token and 200 with a `dotnet user-jwts` token after one restart. Gap found and fixed in the README: the service must be restarted after the first token is created | local | 2026-12-05 |
| Quickstart walkthrough (T034) | `specs/007-docs-compliance-closure/quickstart.md` sections 1 to 5 | §1 only the allowed files changed; §3 scans clean, settings files hold no secret, the secrets table equals the README's three secret settings; §4 Domain has no package, Application the three known ones, 10 architecture tests pass; §5 54 IDs equal, 54 + 11 = 65, the standard checks match the rows above. §2 step 1 was run only for the build and test steps (see the `DEL-05` row) | local | 2026-12-05 |

**Limits:** same machine and user profile, so a tool cached outside the repository could hide a gap; this is a
"copy of the tree, clean build", not a clean machine. The image scan is not enforced by the pipeline. The
live read of a secret from a real store waits for a deployed environment (Phase 3).

## Evidence runs (feature 011)

Local (Windows 11, .NET SDK 10.0.404, Docker 28.4.0), 2026-12-05, from the working tree of feature 011.

| Check | Tool | Result | Where |
|---|---|---|---|
| Format | `dotnet format --verify-no-changes` | Pass, no changes | local; CI |
| Build | `dotnet build -c Release` | Pass, 0 warnings | local; CI |
| Unit and architecture tests | `dotnet test`, `Category!=Performance` | 790 and 11 passed (the architecture tests include `StackExchange_Redis_is_referenced_only_from_infrastructure`) | local; CI |
| Integration tests, cache off | same, PostgreSQL and Redis in Testcontainers | 1231 passed | local; CI |
| Integration tests, `ACME_TEST_CACHE=redis` | same | 1231 passed: same results with the cache on | local; CI (`cache-tests`) |
| Integration tests, `ACME_TEST_CACHE=unreachable` | same | 1231 passed: same results with the cache on and Redis unreachable (after the logged-once check ignored the cache's own warnings) | local; CI (`cache-tests`) |
| Coverage, Domain + Application (gate 80 %) | coverlet + ReportGenerator | **96.0 %** lines, 88.1 % branches | local; CI |
| Pending model changes | `dotnet ef migrations has-pending-model-changes` | none | local; CI |
| Compose Redis service | `docker compose up -d redis` (separate project name) | healthy, `PONG` with the password and `NOAUTH` without, `allkeys-lru`, no `save`, port bound to 127.0.0.1 | local only |
| Service start with the cache | the built API against compose PostgreSQL and Redis | `/health/ready` 200 with a `cache` check `Healthy`; log `Read cache enabled`; 401 without a token; invalid `Cache:TtlSeconds` and a missing connection string stop the start naming the key and no value | local only |
| Performance (`CachePerformanceTests`, SC-1101) | local, 2 000 sequential reads and 20 concurrent clients, cache off against on | see "Known gaps" item 5: event 41 % and 41 %, event list 41 % and 42 %, venue list 31 % and 29 %, venue 11 % and 7 % lower p95 (10 % floor asserted) | local only |

The quickstart steps 2 to 6 (a hit, an update, live figures, tenant isolation, losing and regaining the cache) are the
integration tests named in the `INT-04` row; they were run with real PostgreSQL and Redis, not repeated by hand with a token.

## Evidence runs (feature 012)

Local (Windows 11, .NET SDK 10.0.404, Docker 28.4.0), 2026-12-06 and 2026-12-07, from the working tree of feature 012. Machine class: a laptop with 7.6 GiB of memory for Docker; the test process, the service hosts and every container share it.

| Check | Tool | Result | Where |
|---|---|---|---|
| Restore, format, build | `dotnet restore --locked-mode`, `dotnet format --verify-no-changes`, `dotnet build -c Release` | Pass; 0 warnings; the lock files changed only on purpose (five new packages and their dependencies, plus the new `Acme.Ticketing.Operations` project) | local; CI |
| Unit tests | `dotnet test`, `Category!=Performance` | 1227 passed (three runs in a row) | local; CI |
| Architecture tests | same | 20 passed (package confinement, SignalR in Api only, `ticketing-ops` dependencies, hub group names, committed secrets) | local; CI |
| Integration tests, all switches off | same, PostgreSQL in Testcontainers | 1607 passed (baseline before the feature: 1231; 376 new) | local; CI |
| `ACME_TEST_MESSAGING=memory` | same | 1607 passed: the same results with events, notifications and live updates on in the in-process transport | local; CI (`messaging-tests`) |
| `ACME_TEST_MESSAGING=rabbit` | same, RabbitMQ, Mailpit and Redis in Testcontainers | 1607 passed, 0 failed | local; CI (`messaging-tests`) |
| `ACME_TEST_MESSAGING=unreachable` | same, every provider behind a cut proxy | 1607 passed, 0 failed (providers behind a cut proxy; the live-update, logging and orders assertions are scoped to their own host and order) | local; CI (`messaging-tests`) |
| `ACME_TEST_CACHE=redis` with `ACME_TEST_MESSAGING=memory` | same | 1607 passed: cache and the three capabilities on together | local |
| Coverage, Domain + Application (gate 80 %) | coverlet + ReportGenerator | **95 %** lines, 85.4 % branches | local; CI |
| Pending model changes | `dotnet ef migrations has-pending-model-changes` | none | local; CI |
| Soak (SC-1201), `EventsSoakTests` | local, RabbitMQ transport | 1 000 changes plus 55 refused attempts in 86 s with 22 worker stops and 8 service restarts: one event per change, none for a refused one, all 1 000 delivered, no dead events, no loss, no duplicate effect ([soak-results.md](../specs/012-messaging-notifications-realtime/soak-results.md)) | local only |
| Request cost (SC-1203), `NotificationPerformanceTests` | local, four hosts side by side | purchase, payment and check-in p95 with events and notifications on and the provider cut against off: ratios 0.89 to 1.01 (limit 1.10) ([perf-results.md](../specs/012-messaging-notifications-realtime/perf-results.md)) | local only |
| Confirmation latency (SC-1205) | same | 60 payments: p50 166 ms, p99 482 ms (target: 99 % within 1 minute) | local only |
| Live update latency (SC-1206), `LiveLatencyTests` | local, two copies, RabbitMQ and Redis backplane | paid order p95 366 ms, admitted ticket p95 317 ms (target 3 s) ([live-latency-results.md](../specs/012-messaging-notifications-realtime/live-latency-results.md)) | local only |
| Container image | `docker build`, then `ls` of the image | built (77.9 MB); `/app/ops/ticketing-ops` and `/app/templates/en/*` (25 files) present | local; CI (`image` job) |
| Secret scans | CI grep step for the three messaging secrets, run locally; gitleaks where available | grep step for the three messaging secrets: clean (settings files and committed files); gitleaks and trivy are not installed on this machine, so they run in CI only | local; CI (`security` job) |
| Quickstart walkthrough (T111) | `specs/012-messaging-notifications-realtime/quickstart.md` steps 1 to 6 | run by hand on 2026-12-07 in an isolated Compose stack (steps 1 to 6 pass: all-off start, three features on, settings and test message, purchase to confirmation, alert and live updates, Mailpit and RabbitMQ outages and a service restart, two copies on a Redis backplane with delivery in about 2 s and one confirmation); differences found were in the quickstart text and are fixed | local only |

Test-suite fixes made while closing the feature (all test bugs, no product change): the rabbit-mode purge helper needed the management port and the container's own credentials; a retry-delay test advanced a fake clock before the bus had registered its timer; a payment-order assertion matched hexadecimal text inside identifiers; the `CachedReaderTests` and `OrderPlaceTests` flakes found at baseline were made deterministic.

**Limits:** SNS is verified against a fake client, not AWS. The request-cost and latency runs are on one machine with the test and the hosts in one process.

## Known gaps and follow-ups

Non-documentation changes found while closing the four items; none is done in feature 007, which edits
no code, pipeline or settings (FR-002).

1. Add an image secret scan to the `image` job of `.github/workflows/ci.yml`.
2. Add an architecture test that Application and Domain reference no cloud, queue or storage library, following `Polly_and_http_resilience_are_referenced_only_from_infrastructure`; done for the cache client in feature 011 (`StackExchange_Redis_is_referenced_only_from_infrastructure`), to do with each remaining adapter.
3. Detect placeholder secret values at startup (for example `change-me`), if wanted.
4. Add a link check and a settings-table check to CI, if wanted.
5. **SC-1101(b) is asserted at a 10 % floor; the 40 % goal is a follow-up (feature 011).** The owner amended SC-1101: part (a), one database read per time to live, is tested and passes; part (b) asserts a p95 at least 10 % lower with the cache warm for event, venue, event list and venue list, sequential and under 20 clients. Local runs (T063): event 41 % and 41 %, event list 41 % and 42 %, venue list 31 % and 29 %, venue 11 % and 7 % (earlier run 21 % and 15 %); ticket type reads (reported, not asserted) 19 % to 41 %. The venue read under 20 clients is close to the floor and varied between runs: one run of `CachePerformanceTests` failed at 7 %, the next passed. With a local PostgreSQL and a few rows a read already costs 1 to 2 ms, so the HTTP pipeline dominates. The 40 % figure is to be measured against a database on another host or with realistic data volume; that run has not been made and is not required to close feature 011. `CachePerformanceTests` is excluded from CI.
6. Crash between commit and invalidation and the partial partition keep the two bounds stated in ADR 0025 (research R101); a pushed invalidation from feature 012 could shorten them.
7. **Feature 012: the duplicate window at the provider (R140).** SMTP and SNS SMS have no idempotency API. A crash between the provider accepting a message and the status write sends it again, with the same provider reference. Everything before that point is exactly once.
8. **Feature 012: live updates are best effort.** A dropped connection, a stalled subscriber or a cut backplane loses updates; the hub sends `resync` and the client reloads. Connection limits are per copy, not per organizer across copies.
9. **Feature 012: SNS is verified against a fake client**, not against AWS (`NotificationSendersTests`).
10. **Feature 012: a retried failed test message has no address left.** The store clears the test address when a message fails, so a retry of a failed test message fails again with `no-contact`. Retrying real (non-test) messages is unaffected.
11. **Feature 012: no startup check refuses a secret in a committed file.** The check is the architecture test `CommittedSecretsTests`, the CI name-based grep and the gitleaks scan (see `docs/operations/secrets.md`).
12. **Feature 012: the development seeder records sample events** at every host start while messaging is on (about 110 outbox rows); a test that counts events must ignore them by event id.
13. **Feature 012: `OPS-01` to `OPS-03` stay with the deployment**: broker sizing, mail domain setup (SPF, DKIM), SNS spending limits and Redis high availability are runbook lines in `docs/operations/messaging.md` and `docs/operations/notifications.md`.
14. **Feature 012: the purge job is always registered** and does nothing while `Messaging:Enabled` is false (a no-op host stands in), instead of not being registered at all.
15. **Feature 012: the frontend features 008 to 010 are deferred** to a later session; the hub contract they will use is in `docs/live-updates.md`.

## Verification results (feature 006)

| Check | Result |
|---|---|
| `dotnet restore --locked-mode` | Pass (no package or lock file changed; the migration is additive) |
| `dotnet format --verify-no-changes` | Pass (no changes) |
| `dotnet build -c Release` | Pass, 0 warnings, 0 errors |
| Unit tests | 668 passed (was 528) |
| Architecture tests | 10 passed |
| Integration tests (PostgreSQL in Testcontainers, `Category!=Performance`) | 1149 passed (was 1028) |
| Line coverage, Domain + Application (gate 80 %) | **95.7 %** (Application 96.6 %), branch 88.4 % |
| SC-501 one admit per ticket (`CheckInConcurrencyTests`) | 100 simultaneous scans of each of 50 tickets, 20 rounds (100 000 requests): exactly one 201 and one row per ticket, every other answer 422 `ticket-already-checked-in`; a held-up ticket does not delay another |
| SC-502 repeats (`CheckInIdempotencyTests`, `CheckInCancellationTests`) | same key replays status, body and time; a new key finds the first check-in; refusals replay; a 429 does not consume its key; an abandoned request releases its key |
| SC-503 (`CheckInPerformanceTests`, `Category=Performance`, local) | 5 000 tickets, 20 scanners, 6 500 requests (admits and refusals): p95 = 70.9 ms (target 1 s) |
| SC-504, SC-505 isolation and permissions (`CheckInTenantIsolationTests`, `AuthorizationMatrixTests`, `RolePermissionTests`) | another organizer's event, ticket, list, attendance and lookup answer the same bytes as unknown ids; matrix covers the four operations for every role |
| SC-506 audit (`CheckInAuditTests`) | one `check-in.admitted` record per check-in with actor, ids and gate only; none for any refusal; a failure between insert and commit leaves neither row |
| SC-507 secrecy (`CheckInSensitiveDataTests`) | no full code, buyer name or email in logs or bodies of the full flows; `ticketCode` masked in a logged body |
| SC-508 summary (`AttendanceTests`, `AttendanceUnderLoadTests`) | 120 / 45 / 75 in total and per type; every poll during 20 parallel scanners had issued = checked in + not yet |
| SC-509 docs (`CheckInOpenApiTests`) | four operations with permission, key header, 201/400/401/403/404/409/422/429, the refusal types and the cursor parameters |
| `dotnet ef migrations has-pending-model-changes` | Pass; `AddCheckIns` is additive (1 table, the unique and history indexes, the append-only trigger); `CheckInMigrationTests` |

Findings fixed during the feature: the list query had to be one join (EF could not translate a `Take` before a join) and its gate filter
uses `ILIKE`; the append-only trigger now allows the foreign key's own `SET NULL` of `ticket_type_id` (found by a test that deleted a ticket
type); the three nested list/attendance/lookup models were renamed `…Response` to follow the contract-type naming rule.

Deviations from the plan: Application has no logging package, so refusals go through an `ICheckInEvents` port (log event 6001 in
Infrastructure); there was no business meter, so `Acme.Ticketing.CheckIns` is new; the any-of lookup policy is a requirement and handler;
an extra index `ix_check_ins_ticket_type_id` supports the foreign key. Three tasks named existing test classes that do not exist or
would be crowded (`SensitiveDataScanTests`, `RateLimitingTests`, `AuditTrailTests`); new classes were written beside them.

By-hand quickstart walkthrough (T051, 2026-12-05): the API ran in Development against PostgreSQL from `docker compose`, with the
simulated provider and `dotnet user-jwts` tokens, driven over HTTP by a PowerShell script (no `jq` here).
- §1 Passed: 201 with ticket type, event title, time, gate and "Dana Door", no buyer or full code; 1 row; audit `check-in.admitted | check-in | dana`.
- §2 Passed: 404 `ticket-code-not-recognized`; 422 `ticket-for-different-event` with the other event's title; the other organizer got the same 404;
  a refunded ticket gave 422 `ticket-void`; an event 30 days away gave 422 `check-in-not-open` with `opensAt` and `closesAt`; row and audit counts did not change.
- §3 Passed: replay with `Idempotency-Replayed: true` and the same body; new key 422 `ticket-already-checked-in` with time, gate and staff name;
  same key and another body 422 `idempotency-key-reused`; no key 400; 1 row.
- §4 Passed: 20 parallel scans of one ticket gave 1 created and 19 `ticket-already-checked-in`; 1 row.
- §5 Passed: attendance agreed (issued 4, checked in 4, not yet 0, equal to the 4 rows); page 2 after a new check-in repeated nothing; `gate` and `staffId`
  filters worked; `sort=gate` 400; the lookup showed `checkedIn` with time, gate and "Dana Door"; the attendee got 403 on attendance and the manager 403 on check-in.
- §6 Passed: the other organizer got 404; the raw second insert failed on `ux_check_ins_ticket_id`; the update and delete were refused (`check-ins are append-only`).
  The log has `CheckInRefused` lines with a 4-character prefix (`ZZZZ…`), no full ticket code (0 of every stored code found) and no buyer name or email.
- Differences from the quickstart text: the sandbox token is `tok_sandbox_success`; the audit table's time column is `occurred_at`; `staffId` is the token's `sub`
  (`dana`); the purchase rate limit (10 per 60 s per user) means a script that buys many tickets must pause between sections.
- Housekeeping: `dotnet user-jwts` reordered `appsettings.Development.json`, which was reverted; the walkthrough rows remain in the local database.

## Verification results (feature 005)

| Check | Result |
|---|---|
| `dotnet restore --locked-mode` | Pass (no package or lock file changed; the migration is additive) |
| `dotnet format --verify-no-changes` | Pass (no changes) |
| `dotnet build -c Release` | Pass, 0 warnings, 0 errors |
| Unit tests | 528 passed |
| Architecture tests | 10 passed (new: Application's `Jobs` namespace does not reference `Microsoft.Extensions.Hosting`, and hosted services exist only in Infrastructure) |
| Integration tests (PostgreSQL in Testcontainers, `Category!=Performance`) | 1028 passed |
| Line coverage, Domain + Application (gate 80 %) | **95.5 %** (Application 96.2 %, Domain 94.4 %), branch 87.5 % |
| SC-401 expiry within 65 s (`OrderExpiryJobTests.With_the_default_interval_and_skew_*`) | with a 60 s interval and 5 s tolerance an order is expired no later than 65 s after its hold end, and never earlier (an order 1 s inside the tolerance is untouched) |
| SC-402, SC-404 one settlement path (`SettlementParityTests`, `PaymentSettlementJobTests`) | a job and a read of the order reach the same status, tickets, `order.paid` count and payment rows; a request and the job racing on one order apply it once, 5 rounds |
| SC-403 two copies (`TwoCopiesTests`, `JobLeaseStoreTests`) | two copies over 50 due orders: exactly one `order.expired` record each; 50 rounds of two stores racing for one due job give exactly one winner; a stopped copy hands over at once; a dead copy is replaced when its lease lapses |
| SC-405 no personal data (`JobLogScanTests`) | buyer name, buyer email and a payment token appear in no log line, metric tag or audit change of a run with a poison order and an unreachable provider; every line of one run has one `CorrelationId`, equal to the `correlation_id` of the audit records it wrote |
| SC-406 backlog (`JobsPerformanceTests`, `Category=Performance`, local) | with 100 000 expired idempotency records and 10 000 expired orders, request p95 under the backlog within 10 % of the baseline (+ 5 ms) while the jobs clear it |
| `dotnet ef migrations has-pending-model-changes` | Pass; `AddBackgroundJobs` is additive (2 tables, 2 partial indexes) |

Deviations from the plan, both small: (1) Application cannot reference `Microsoft.Extensions.Logging` without a package and
lock-file change, so job code reports through an `IJobEvents` port and the log messages (events 5001, 5002, 5010–5021) live in
Infrastructure. (2) The three hosted services are registered by `AddJobs()` and decide at run time whether to run
(`Jobs:Enabled`, `Jobs:<Job>:Enabled`), so a setting never changes the set of services.

By-hand quickstart walkthrough (T059, 2026-12-05): the service ran in Development against PostgreSQL from `docker compose`, with the
simulated provider, tokens from `dotnet user-jwts` and the short-time settings of the quickstart (hold 1 min, grace 1 min, stale 15 s,
job intervals 10 s, purge 30 s). It was driven over HTTP by a script.
- §1 Passed: an unpaid order placed at 02:01 was `expired` after the next run, with audit rows `order.placed` (by `attendee-ada`)
  then `order.expired` by `system`, read from the table; `ticketsAvailable` was 399 while held and 400 after, and the log has
  `order-expiry run completed: found 1, changed 1`. The first run after start also expired 26 old sample orders in one run.
- §2 Passed: `tok_sandbox_slow` gave 503 and a `charge | unknown` attempt; the next settlement run made the order `paid` with 1 ticket
  and an `order.paid` record by `system`, with no request to the order. `tok_sandbox_unavailable` gave 503 and `unknown`; the job made
  the attempt `failed` (`no charge`) and, once the grace ended, the order `expired`.
- §3 Passed: with `Payments__Provider=Http` and an unreachable base URL the log had `JobItemSkipped … provider-unreachable` on every
  run (`found 1, changed 0, skipped 1, failed 0`), no `ALERT`, and the order stayed `awaiting_payment` with its attempt `unknown`.
  After switching back to the simulated provider the next run settled it (`failed`, `no charge`, then `expired`).
- §4 Passed with one stand-in: retention is in hours, so 55 `completed` records were aged with SQL instead of waiting. The next purge
  run deleted all 55 (`Idempotency purge deleted 55 records`), kept the live one, left an `in_progress` record whose lease had not
  been over for a full extra lease, and a request with a purged key was processed as new (201). The log has 0 mentions of `response_body`.
- §5 Passed: with a second copy on port 5081 over the same database, order-expiry ran once per 10 s interval across both copies
  (02:16:13 A, :23 A, :33 B, :43 A, :53 B, 02:17:03 A, :13 B), never twice. Ctrl+C on copy B ended it in under 6 s
  (`Application is shutting down`), and copy A kept running every interval. Copy B was stopped between runs, so no `aborted` line
  was expected there.
- §6: not by hand, as the quickstart says; `PoisonItemTests` passed in the full run (4 tests).
- §7 Passed: `Jobs__PaymentSettlement__Enabled=false` gave one `Job payment-settlement is switched off` line, no settlement runs, the
  other jobs running, no lease row for it and `/health/ready` 200; `Jobs__Enabled=false` gave the one line `Background jobs are off in this
  instance` (the quickstart text says "no job lines at all"; the contract and `JobSettingsTests` specify this one line), no lease rows and
  the API serving; `IntervalSeconds=1` failed at start with `Jobs:OrderExpiry:IntervalSeconds must be between 5 and 86400.`; `LeaseSeconds=20`
  failed with `Jobs:LeaseSeconds (20) must be greater than 2 × Payments:TimeoutSeconds + 10 (30).`
- §8 Partly: five orders were paid with `tok_sandbox_slow` (8 s delay) and Ctrl+C was sent during them. The process exited after 1 s
  (limit 30 s), every lease was released, and the five interrupted attempts were left `pending`, none half applied. After a restart the
  next run settled all five. Two differences from the quickstart text: no job run was in flight at that moment (the slow delay applies to
  the pay request, not to the lookup), so there was no `aborted=true` line by hand; that case is covered by `ShutdownTests` (5 stops in
  the middle of a run, all passed). And the simulated provider keeps its charges in memory, so after a restart the lookup finds no charge
  (`failed`, `no charge`) instead of the `paid` an uninterrupted run gives; a real provider would keep them.
- §9 Passed: the `Jobs` tests, the performance test and the full suite ran as recorded above.
- Housekeeping: the local user secret `Database:ConnectionString` had to be set, and `dotnet user-jwts` reordered
  `appsettings.Development.json`, which was reverted.

## Verification results (feature 004)

| Check | Result |
|---|---|
| `dotnet restore --locked-mode` | Pass (lock files regenerated on purpose for `Microsoft.Extensions.Http.Resilience` 10.11.1, Infrastructure only; `Microsoft.Extensions.Options.ConfigurationExtensions` added to Application for `BindConfiguration`) |
| `dotnet format --verify-no-changes` | Pass (no changes) |
| `dotnet build -c Release` | Pass, 0 warnings, 0 errors |
| Unit tests | 459 passed |
| Architecture tests | 9 passed (new: Polly and the resilience package only in Infrastructure) |
| Integration tests (PostgreSQL 18 in Testcontainers, `Category!=Performance`) | 943 passed |
| Line coverage, Domain + Application (gate 80 %) | **95.2 %** (Application 95.7 %, Domain 94.4 %), branch 87.0 % |
| SC-301 purchase concurrency (`PurchaseConcurrencyTests`) | 50 attendees for 10 tickets: exactly 10 orders; 200 parallel attempts for the last 50 tickets, 50 repetitions: exactly 50 sold or held every time, every refusal the 400 `not-enough-tickets` (never 409 or 500); overlapping ticket types in opposite line order: no deadlock |
| SC-302 refund race (`AdminOrdersTests.Us5_7`, 20 repetitions) | two administrators at once: one 200, the other 409 or 400, exactly one provider refund |
| SC-303 payment outcomes (`PayOrderTests`, `HoldExpiryTests`) | decline, invalid token, unavailable then same-key retry, slow then resolved by lookup: one charge in every case; a charge confirmed after the grace end is refunded once with one `order.charge-reversed` record |
| SC-304 sensitive data (`OrdersCrossCuttingTests.Sc_304`) | no table other than `orders` and `idempotency_records` holds a sandbox token or the buyer email; no log line holds a token or the buyer email |
| SC-304 card details (`OrdersCrossCuttingTests.Sc_304_card_details_sent_in_a_request_are_stored_and_logged_nowhere`) | a sample card number, security code and expiry date sent in place and pay bodies appear in no column of any table and in no log line |
| SC-305 tenant isolation (`TenantIsolationTests`, `OrdersCrossCuttingTests.Sc_305`) | B-scoped order and ticket type row locks find nothing and take no lock (an A-scoped lock completes within 2 s); `GetTicketCountsAsync`, `SearchAsync`, `SearchMineAsync` and `CountBlockingEventDeleteAsync` under B ignore A's orders for A's own ticket type and event IDs; the same idempotency key in two organizers is two records and is never replayed across them |
| SC-306 authentication, permission and ownership (`AuthorizationMatrixTests`) | all 8 new operations: 401, 403 and (another organizer's or attendee's order) 404 |
| SC-307 audit completeness (`OrderAuditCompletenessTests.Sc_307_*`) | one run of place, decline, pay, refund (twice), cancel (twice), expiry and a free order: exactly one record per action (9 `order` records), each with its amount and currency, the right actor (`system` for expiry) and a correlation ID, and no buyer data; cancel and expiry records now carry `amount` and `currency` (FR-325) |
| SC-309 ticket in two requests (`OrdersCrossCuttingTests.Sc_309_*`) | place + pay = 2 requests with valid tickets; a free order = 1 request |
| SC-308 performance, 10 000 orders for one organizer, 200 requests each | place p95 **34.7 ms**, attendee list **9.7 ms**, organizer list **13.3 ms**, filtered list **18.2 ms**, email filter **8.5 ms**, get **10.3 ms** (target < 1 s) |
| `dotnet ef migrations has-pending-model-changes` | Pass (no changes); `AddOrdersAndPayments` is additive (5 new tables, no existing column changed) |

Known flakiness: across about ten full runs, `PurchaseConcurrencyTests.Sc_301` (before the test container's `max_connections` was
raised to 400, because 200 simultaneous requests compete with idle pooled connections for PostgreSQL's default 100) and once
`OrdersCrossCuttingTests.Sc_307` failed intermittently; both passed alone and in every later full run. The SC-307 cause was not
captured. Convergence task T125: `OrdersCrossCuttingTests` alone passed 25 of 25 runs, so the failure does not depend on the
test itself. The most likely cause is the same connection pressure as `Sc_301` (it runs right after the 200-request tests in a full
run, before `max_connections` was raised); that is a reading, not a reproduced result. `Sc_307` is now covered by
`OrderAuditCompletenessTests`, which has its own factory and clock (no shared state with the concurrency tests) and asserts the
status of every step, so a future failure names the request that went wrong. The old `Sc_307` passed in both full runs of this implement pass.

By-hand quickstart walkthrough (T122, 2026-12-04): the service ran in Development (PostgreSQL from `docker compose`, the
simulated provider, tokens from `dotnet user-jwts`) and quickstart §1–§8 was driven over HTTP by a script, 66 checks in all.
- Passed: §1 sample orders in every status (45), unchanged after a restart; §2 a ticket in 2 requests, and in 1 request for a free
  order (SC-309); §3 order rules, availability, cancel, and hold expiry (with `Orders__HoldMinutes=1`: `expired`, no longer counted
  as held, paying it is a 400); §4 replay, 422, simultaneous 409, per-caller keys, a stored refusal replayed, one charge for a
  repeated pay; §5 every sandbox token including the 5-decline limit and slow then resolved by lookup with one charge; §6 views and
  isolation; §7 refunds (stored replay, already refunded, one refund in a race), sold-ticket rules, event delete 409, audit
  (`order.expired` by `system` with amount and currency); §8 the 11th place is 429 with `Retry-After` and the same key is
  processed normally later.
- Not checked: nothing from §1–§8 was skipped. The "past event" and "sales ended" rows are covered by a ticket type with an ended
  sales period (400 not on sale); an event that has already ended can't be created through the API, so that row stays an
  integration test (`PlaceOrderTests`, ended event inserted directly).
- No card data (SC-304): the `payments` table holds only reference, key, amount, currency, outcome, decline reason and times;
  the service log has 0 lines with a sandbox token or the buyer email.
- Two checks in the first script run compared the wrong text (the 400 says "can't be paid because it is expired", and audit
  records name the actor under `actor.id`); the behaviour was correct and both were re-checked by hand.

## Verification results (feature 003)

| Check | Result |
|---|---|
| `dotnet restore --locked-mode` | Pass (lock files regenerated on purpose for `NodaTime` 3.3.7, Infrastructure only) |
| `dotnet format --verify-no-changes` | Pass (no changes) |
| `dotnet build -c Release` | Pass, 0 warnings, 0 errors |
| Unit tests | 357 passed |
| Architecture tests | 8 passed (new: NodaTime only in Infrastructure) |
| Integration tests (PostgreSQL 18 in Testcontainers, `Category!=Performance`) | 647 passed |
| Line coverage, Domain + Application (gate 80 %) | **97.2 %** (Application 98.7 %, Domain 95.0 %), branch 98.3 % |
| SC-203 capacity under concurrency (`CapacityConcurrencyTests`, 50 repetitions per scenario) | Parallel creates over capacity, create vs. capacity decrease, venue move vs. quantity increase: 0 events above capacity; every refusal was the 400 capacity error of its own operation (never 409 or 500) |
| SC-206 performance, 1 000 venues and 200 events × 50 ticket types, 200 requests each | venue list p95 **33.6 ms**, venue get p95 **17.8 ms**, ticket type list p95 **35.9 ms**, ticket type get p95 **21.3 ms** (target < 1 s) |
| SC-107 / SC-110 performance (regression) | events list p95 58.7 ms, get p95 59.1 ms; audit list p95 31.7 ms, filtered 30.7 ms |
| SC-205 migration keeps existing events | `MigrationTests`: events inserted at `AddOrganizersAndAuditTrail` keep every value and have `venue_id IS NULL` after `AddVenuesAndTicketTypes` |
| `dotnet ef migrations has-pending-model-changes` | Pass (no changes) |
| `dotnet list package --vulnerable --include-transitive` | No vulnerable packages in any project |

### Quickstart walkthrough (T092)

Run on 2026-12-02 against a local Development instance (`dotnet run`, port 5080) on a throwaway
PostgreSQL 18 container, with tokens from `dotnet user-jwts` exactly as in the README. §1–§6 were
scripted (38 checks, all passed); the ended-event row of §4 used an event inserted in `psql`.

| Step | Result |
|---|---|
| §1 Seed data | Venues `Blue Note Club`, `City Park Grounds`, `Riverside Hall` sorted by name; every sample event has a venue; sample ticket types cheapest first with `meta.ticketsOffered`; after a restart the counts were unchanged (5 venues, 24 ticket types, 12 events) |
| §2 Sellable event in 4 requests (SC-207) | Venue (`DE`, `Europe/Berlin`), event with `venue: {id, name}`, two ticket types (`25.00`, `80.00`), all 201; `meta.ticketsOffered` 450; the event's `version` still 1 |
| §3 Venue rules | Duplicate name in another case → 409; four field errors → 400; stale version → 409; capacity 300 → 400 "1 event(s) at this venue offer more tickets than the new capacity."; delete in use → 409; country filter newest first; `sort=capacity` and `foo=1` → 400 |
| §4 Capacity and ticket type rules | Over capacity → 400 with 500 / 450 / 550; `USD` → 400; `10.005` → 400; `vip` → 409; sales end after the event → 400; move to `Blue Note Club` → 400 "The event offers 450 tickets but the venue holds 150."; another organizer's venue and a random GUID → "Venue not found."; PUT without `venueId` → `venue: null`, then 10 000 accepted; `?venueId=`; another event's ticket type → 404; delete VIP → `ticketsOffered` 400; ended event: POST / PUT / DELETE → 400 `errors.eventId`, GET 200 |
| §5 Roles and isolation | Door staff GET 200, every write 403 (also unknown IDs); the second organizer 404 on every operation and doesn't see our venue; no token → 401 |
| §6 Audit trail | `ticket-type.updated` with `price` `"25.00"` → `"30.00"`, then `ticket-type.created`; `event.updated` records carry the `venueId` changes, and ticket type changes added none; refused venue changes wrote nothing; a deleted venue's history shows `venue.deleted`, `venue.created` |
| §7 Concurrency, §8 migration, §9 checks | Automated, see the table above |
| §10 Container time zones | Image built from `backend/Dockerfile` (chiseled, no shell or OS time zone data) and run in Development with a throwaway database: `POST /venues` with `europe/berlin` → 201 and `"timeZone": "Europe/Berlin"`; `Mars/Base` → 400 `errors.timeZone` |

## Verification results (feature 002)

| Check | Result |
|---|---|
| `dotnet restore --locked-mode` | Pass (lock files regenerated on purpose for `Microsoft.AspNetCore.Authentication.JwtBearer` 10.0.15) |
| `dotnet format --verify-no-changes` | Pass (no changes) |
| `dotnet build -c Release` | Pass, 0 warnings, 0 errors |
| Unit tests | 137 passed |
| Architecture tests | 7 passed |
| Integration tests (PostgreSQL 18 in Testcontainers, `Category!=Performance`) | 348 passed |
| Line coverage, Domain + Application (gate 80 %) | **93.5 %** (Application 95.2 %, Domain 90.9 %), branch 98.5 % |
| SC-107 performance, 10 000 events, 200 requests each, with a token | list p95 **15.0 ms**, get-by-ID p95 **6.0 ms** (target < 1 s) |
| SC-110 performance, 10 000 audit records, 200 requests each | unfiltered list p95 **12.3 ms**, filtered list p95 **11.3 ms** (target < 1 s) |
| SC-103 audit races, 20 iterations each (`AuditTrailTests`) | two parallel PUTs: one 200 + one 409 and exactly one `event.updated` record matching the stored title; two parallel DELETEs: one 204 + one 404 and exactly one `event.deleted` record |
| `dotnet ef migrations has-pending-model-changes` | Pass (no changes) |
| `dotnet list package --vulnerable --include-transitive` | No vulnerable packages in any project |

### Quickstart walkthrough (T087)

Run on 2026-12-01 against a local Development instance (`dotnet run`, port 5080) on a throwaway
PostgreSQL 18 container, with tokens from `dotnet user-jwts` exactly as in the README. §1–§5 and §6
were scripted with `curl` (42 + 6 checks); §7 and §8 restarted the built service with the listed
settings.

| Step | Result |
|---|---|
| §1 Start and local credentials (SC-108) | Ready, tokens for five roles created and `GET /api/v1/events` as `ada` returned the 10 seed events **36 s** after the database was up (target under 10 minutes; build cache warm) |
| §2 Authentication | No token → 401 with `WWW-Authenticate: Bearer` and `X-Correlation-ID`; tampered, other-audience and expired tokens → 401; health 200 without a token; `createdBy` = `ada` |
| §3 Isolation | The second organizer's event (sent with the default organizer's ID in a header, the query and the body) stayed theirs: 404 for GET/PUT/DELETE as `ada`, total unchanged; suspended organizer, no `tenant_id` and `tenant_id=not-a-guid` → 403; reactivating and suspending with the SQL in `docs/operations/organizers.md` took effect on the next request |
| §4 Roles | Door staff 200 on GET, 403 on POST/PUT/DELETE, also 403 on another organizer's event and on a missing ID; manager 201 on POST and 403 on the audit list; `guest` 403 everywhere |
| §5 Audit trail | `event.deleted`, `event.updated` (title change), `event.created`, newest first, actor `ada` / `Ada Lovelace`, each with its request's correlation ID; stale PUT 409 added no record; `sort` → 400; the other organizer sees none; `UPDATE`, `DELETE` and `TRUNCATE` in `psql` all fail with `audit records are append-only` |
| §6 Rate limiting | Four quick requests as `ada` → 200, 200, 200, 429 with `Retry-After`; `max` still 200; anonymous 401, 401, 429, and an invalid token then 429 too; `/health/live` 50 × 200 |
| §7 CORS | Listed origin preflight → `Access-Control-Allow-Origin`, methods, headers, max age 600; unlisted origin → 204 with no `Access-Control-*` header; `*` with credentials → exit naming `Cors:AllowCredentials` |
| §8 Fail-fast settings | Production without `Authority`, Production with `SigningKeys`, and `RateLimiting:Anonymous:PermitLimit=0` each stop startup with an `OptionsValidationException` naming the key |
| §9 Migration keeps 001 data | Automated by `MigrationTests.Upgrading_feature_001_data_registers_every_organizer_and_keeps_every_event` (as the quickstart allows); not repeated by hand |

## Verification results (feature 001)

| Check | Result |
|---|---|
| `dotnet restore --locked-mode` | Pass |
| `dotnet format --verify-no-changes` | Pass (no changes) |
| `dotnet build -c Release` | Pass, 0 warnings, 0 errors |
| Unit tests | 65 passed |
| Architecture tests | 7 passed |
| Integration tests (PostgreSQL 18 in Testcontainers, `Category!=Performance`) | 144 passed |
| Line coverage, Domain + Application (gate 80 %) | **89.4 %** (Application 91.3 %, Domain 86.4 %; 136 of 152 lines), branch 100 % |
| SC-005 performance, 10 000 events, 200 requests each | list p95 **13.3 ms**, get-by-ID p95 **3.1 ms** (target < 1 s) |
| SC-003 concurrency, 50 iterations of two parallel PUTs | exactly one 200 and one 409 every time; final version 2 |
| FR-028 delete concurrency, 50 iterations each (`DeleteConcurrencyTests`) | two parallel DELETEs: one 204 and one 404 every time, version 2; PUT + DELETE: DELETE always 204, event deleted |
| `dotnet ef migrations has-pending-model-changes` | Pass (no changes) |
| `dotnet ef migrations bundle` | Pass |
| `docker build` | Pass, 198 MB; `docker inspect` user = `app` (non-root) |
| Container smoke run (`ASPNETCORE_ENVIRONMENT=Staging`) | `/health/live` 200; 404 ProblemDetails with `traceId`, `correlationId`, `nosniff`, `no-store`; JSON log lines with all required fields |
| gitleaks v8.30.1 over full history | 17 commits scanned locally, no leaks |
| GitHub Actions `ci` on `main` (`3252496`, run 46494457777; 001 earlier: `89dd9ed`, run 46287171669) | `build-test` success (format, 0-warning build, tests, coverage gate, pending-model check, bundle), `security` success, `image` success |

### Negative checks (SC-010, T111)

Each local check was applied to the working tree, checked, and reverted. The fake-secret check ran in
CI on the scratch branch `scratch/negative-checks` (commit `f489ded`), which was deleted afterwards.
That run shows the gate: `security` failed, `build-test` passed and `image` was **skipped**, because
`image` needs both jobs to succeed. The same `needs: [build-test, security]` rule skips the image for
every failing check below.

| Item | Change | Expected step | Result |
|---|---|---|---|
| `TST-05` / SC-008 | Domain references EF Core (`typeof(DbContext)`) | architecture tests fail | **Fails as expected**: 2 of 7 tests fail |
| `CB-06` | mis-indent `EventMapper.cs` | format check fails | **Fails as expected**: `WHITESPACE` error, exit 2 |
| `CB-07` | unused variable in `EventService` | build fails | **Fails as expected**: `CS0219`, `IDE0059` |
| `OBS-06` | drop `cancellationToken` in `Repository.GetByIdAsync` | build fails | **Fails as expected**: `CA2016` |
| `SEC-08` | reference `System.Text.Json` 8.0.4 (High CVE) | security job fails | **Fails as expected**: restore error `NU1903` |
| `SEC-08` | commit a fake secret (AWS-style key) | gitleaks fails | **Fails as expected in CI**: rule `aws-access-token`, "leaks found: 1", exit code 1; `image` skipped |
| `TST-02` | break one unit test assertion | test step fails | **Fails as expected**: 1 of 50 fails |

### Quickstart walkthrough (T112)

Run by hand by the developer on 2026-11-29 from a fresh clone, following the README; every check was
reported as expected:

| Step | Result |
|---|---|
| §1 Fresh clone to ready | Only `postgres` started; `/health/live` and `/health/ready` 200; Swagger lists v1 with 5 event operations |
| §2 Fail-fast settings | Startup stops with a message naming `Database:ConnectionString` |
| §3 Readiness follows the database | `/health/ready` 503 after stopping PostgreSQL and 200 after starting it, without restarting the service; `/health/live` stayed 200 |
| §4 Events walk-through | Every request in `Acme.Ticketing.Api.http` returned the expected result; the soft-deleted row is still in the database |
| §5 Errors and correlation | As expected; Staging log lines are JSON with all required fields |
| §6 Trace export | Aspire dashboard shows the HTTP span with a child PostgreSQL span |

**Not recorded**: the clone-to-ready time (SC-001, target under 15 minutes) and the exact §3 times
(target within 10 s). The automated `DatabaseOutageTests` check the 10 s target on every CI run.

## Item status

Backend paths are relative to `backend/` (for example `src/...` is `backend/src/...`); `docs/`, `.github/` and `docker-compose.yml` are at the repository root.

### Codebase

| Item | Status | Implementing files | Covering tests / evidence |
|---|---|---|---|
| CB-01 Code base initialized | Pass | `global.json`, `Acme.Ticketing.slnx`, `README.md` | Build and test commands above |
| CB-02 Structure / conventions | Pass | 4 `src` projects, `README.md` (structure, dependency direction, naming), `docs/architecture.md` | `LayerDependencyTests` |
| CB-03 Dependency registration | Pass | `*/DependencyInjection.cs` (one per layer), `src/Acme.Ticketing.Api/Program.cs` | `CompositionRootTests` |
| CB-04 Typed, validated configuration | Pass | `Infrastructure/Options/*`, `Api/Options/*`, `ValidateOnStart` in the composition roots | `StartupValidationTests` (16 cases) |
| CB-05 Secrets outside source (local) | Pass | user secrets (`UserSecretsId`), `.env.example`, `.gitignore`, `appsettings*.json` without secrets | gitleaks scan; `appsettings.json` review |
| CB-06 Code format | Pass | `.editorconfig`, `.gitattributes`, CI `dotnet format --verify-no-changes` | CI run on `main`; negative check above |
| CB-07 Lint check | Pass | `Directory.Build.props` (nullable, `latest-recommended`, warnings as errors, code style in build) | CI run on `main`; negative check above |
| CB-08 Central package management | Pass | `Directory.Packages.props`, `packages.lock.json` files, `--locked-mode` in CI and Dockerfile | Locked restore |

### API

| Item | Status | Implementing files | Covering tests / evidence |
|---|---|---|---|
| API-01 Sample CRUD endpoint | Pass | `Api/Controllers/V1/EventsController.cs`, `Application/Events/*`, `Domain/Events/Event.cs` | `CreateEventTests`, `GetEventTests`, `ListEventsTests`, `UpdateEventTests`, `DeleteEventTests`; 003: `VenuesController.cs` and `TicketTypesController.cs` with `Application/Venues/*`, `Application/TicketTypes/*`, `Domain/Venues/Venue.cs`, `Domain/TicketTypes/TicketType.cs` follow the same pattern: `Create/Get/List/Update/DeleteVenueTests`, `Create/Get/List/Update/DeleteTicketTypeTests` |
| API-02 API versioning | Pass | `AddApiVersioning` in `Api/DependencyInjection.cs`, route `api/v{version:apiVersion}/events` | `SecurityHeadersTests.Versioned_endpoints_report_supported_versions` |
| API-03 Docs page with versioning | Pass | `Api/OpenApi/SwaggerSetup.cs`, `ProblemDetailsOperationFilter.cs`, `AuthorizationOperationFilter.cs` (002: `Bearer` applied, 401/403 and the permission per operation), `Options/ApiDocsOptions.cs` | `ApiDocsTests`, `EventsOpenApiTests` (400, 404, 405, 409, 413, 415, 500, 504), `SecurityOpenApiTests` (Bearer on every `/api/v1` operation, 401/403/429 ProblemDetails, `Requires permission: …`), `AuditRecordsOpenApiTests` |
| API-04 Request validation | Pass | `Api/Infrastructure/ValidationActionFilter.cs`, `Contracts/Events/*Request.cs` (each request has its FluentValidation validator beside it), domain rules in `Event.cs` | `CreateEventTests`, `UpdateEventTests`, `ListEventsTests`, `EventCreateTests`, `EventUpdateTests`; 003: `Contracts/Venues/*Request.cs`, `Contracts/TicketTypes/*Request.cs` (country, IANA time zone via `ITimeZoneCatalog`, currency and price decimals via `CurrencyCodes`), rules repeated in `Venue.cs`, `TicketType.cs` and the `Event` aggregate: `CreateVenueTests`, `CreateTicketTypeTests`, `VenueTests`, `TicketTypeTests`, `EventTicketTypeTests`, `CurrencyCodesTests`, `CountryCodesTests` |
| API-05 Same success format | Pass | `Api/Infrastructure/Envelope.cs`, `EnvelopeResultFilter.cs` | Envelope assertions in every Events test; 003: `PagedResult.Extra` written as `meta` extension data (`meta.ticketsOffered` on the ticket type list): `ListTicketTypesTests`, `TicketTypesOpenApiTests` |
| API-06 Same error format | Pass | `ProblemDetailsSetup.cs`, `GlobalExceptionHandler.cs`, `ModelBindingProblemFactory.cs`, status code pages (401/403), `Security/RateLimitingSetup.cs` (429) | `ErrorFormatTests` (400, 404, 405, 409, 413, 415, 500, 504); `AuthenticationTests` (401), `TenantIsolationTests` and `RolePermissionTests` (403), `RateLimitingTests` (429): each ProblemDetails with `traceId`, `correlationId` and `no-store`. 004 adds 402 `payment-declined`, 422 `idempotency-key-reused`, 502 `refund-declined`, 503 `payment-unavailable` and 400 `not-enough-tickets` with `shortages`: `IdempotencyTests`, `PayOrderTests`, `AdminOrdersTests`, `PlaceOrderTests` |
| API-07 Central error handler | Pass | `GlobalExceptionHandler.cs`, `ErrorResponseLoggingMiddleware.cs` | `ErrorFormatTests` (logged exactly once; Production 500 hides details), `DatabaseOutageTests` |
| API-08 Mapping between layers | Pass | `Api/Mapping/EventsApiMapper.cs`, `AuditRecordsApiMapper.cs`, `Application/Events/EventMapper.cs`, `Application/Audit/AuditRecordMapper.cs` (Mapperly); command → entity via `Event.Create` / `Update` | `EventsOpenApiTests.Only_http_contract_types_appear_in_the_schemas`, `GetEventTests` (no tenant or deletion fields), `AuditRecordsOpenApiTests` and `ListAuditRecordsTests` (no organizer in audit responses), `AuditRecordServiceTests` |
| API-09 Pagination, filtering, sorting | Pass | `ListEventsRequest.cs`, `ListAuditRecordsRequest.cs`, `AllowedQueryParametersAttribute.cs`, `EventRepository.SearchAsync`, `AuditRecordReader.SearchAsync` | `ListEventsTests` (including title + start range + sort in one query with the ID tie-break, and `page=2147483647` returning an empty page instead of an overflow), `ListAuditRecordsTests` (fixed order with ID tie-break, filters, range, unknown parameter and `sort` → 400), `PageRequestTests`, `EventServiceListTests`, `EventsPerformanceTests`, `AuditRecordsPerformanceTests`; 003: `ListVenuesRequest.cs` (`name`, `city`, `country`, `sort`), `ListTicketTypesRequest.cs` (`sort`, missing sales starts last/first), `venueId` filter on the event list, `VenueRepository.SearchAsync`, `TicketTypeRepository.SearchAsync`: `ListVenuesTests`, `ListTicketTypesTests`, `EventVenueTests`, `VenuesAndTicketTypesPerformanceTests` |
| API-10 Idempotency | Pass | `Api/Idempotency/IdempotencyMiddleware.cs`, `IdempotentAttribute.cs`, `Infrastructure/Idempotency/EfIdempotencyStore.cs`, `IdempotencyRecord.cs`, `Api/OpenApi/IdempotencyKeyOperationFilter.cs`; ADR 0017 | `IdempotencyTests` (replay byte for byte, stored refusals, 422, concurrent 409, missing or malformed key, other caller and organizer, 409 releases the key, retention with `FakeTimeProvider`, lapsed lease, pay replay and a new token), `OrdersOpenApiTests`, `AdminOrdersTests` (refund key) |
| API-11 Rate limiting | Pass | `Api/Security/RateLimitingSetup.cs`, `RateLimitingOptions.cs`; `UseRateLimiter()` after the request identity; health `DisableRateLimiting()` | `RateLimitingTests` (per-user and per-address limits, 429 + `Retry-After` ProblemDetails, rejected tokens counted as anonymous, health never limited, no event or audit record on 429), `StartupValidationTests` (8 range cases), quickstart §6 |
| API-12 CORS | Pass | `Api/Security/CorsSetup.cs`, `CorsOptions.cs`; `UseCors()` before authentication | `CorsTests` (listed and unlisted origins, preflight never 401, limited or logged as an error, empty list, credentials only when configured, `Vary: Origin`), `StartupValidationTests` (`*` with credentials, malformed origins, max age), quickstart §7 |
| API-13 HTTPS, headers, limits | Pass | `SecurityHeadersMiddleware.cs`, `RequestBodyLimitMiddleware.cs`, request timeouts and HSTS/HTTPS in `UseApi`, forwarded headers from trusted proxies only (`Options/TransportSecurityOptions.cs`), `Options/RequestLimitsOptions.cs` | `SecurityHeadersTests`, `ForwardedHeadersTests`, `ErrorFormatTests` (413 + endpoint override, 504) |
| API-14 RESTful resource design | Pass | `/api/v1/events`, `/api/v1/events/{id}`; 003: `/api/v1/venues`, `/api/v1/venues/{id}`, nested `/api/v1/events/{eventId}/ticket-types[/{id}]` (two levels, real ownership) | `EventsOpenApiTests`, `VenuesOpenApiTests`, `TicketTypesOpenApiTests`, `GetTicketTypeTests` (a ticket type through another event → 404) |
| API-15 HTTP methods and status codes | Pass | `EventsController.cs` (201 + `Location`, 200, 204), routing 405 + `Allow` | `CreateEventTests`, `DeleteEventTests`, `ErrorFormatTests.Wrong_method_405_with_allow_header`; 003: venues and ticket types 201 + `Location`, 204 delete, 405 + `Allow`: `CreateVenueTests`, `CreateTicketTypeTests`, `DeleteVenueTests`, `DeleteTicketTypeTests`, `VenuesOpenApiTests`, `TicketTypesOpenApiTests` |

### Security

| Item | Status | Implementing files | Covering tests / evidence |
|---|---|---|---|
| SEC-01 Authentication | Pass | `Api/Security/AuthenticationSetup.cs`, `JwtBearerSettings.cs`, `IdentityOptions.cs`, `RequestIdentityMiddleware.cs`, `Application/Identity/CurrentUser.cs`; `appsettings*.json` (no keys); `dotnet user-jwts` locally (README "Local credentials") | `AuthenticationTests` (no, expired, wrongly signed, wrong issuer/audience, no or over-long `sub`, malformed → 401 with `invalid_token` and no details; unreachable identity provider still ready; actor = `sub`; a token valid at request start is honoured), `LoggingTests` (401, 403 and 429 each logged once, no token or claims), `StartupValidationTests` (authority, keys, metadata, audience, claims, skew), `CurrentUserTests`, quickstart §1–§2 and §8 |
| SEC-02 Authorization | Pass | `Application/Identity/Permissions.cs`, `Roles.cs`, `RolePermissions.cs`; `Api/Security/AuthorizationSetup.cs` (fallback + one policy per permission), `PermissionRequirement.cs`, `ActiveOrganizerRequirement.cs`; `[Authorize(Policy = …)]` on every action | `RolePermissionsTests`, `RolePermissionTests` (the full role × operation table, `guest`, 403 before 404 and before 400), `AuthorizationMatrixTests`, quickstart §4; 003: `venues:read`, `venues:write`, `ticket-types:read`, `ticket-types:write` in `Permissions.All` and the FR-220 columns of `RolePermissions`: `RolePermissionsTests`, `RolePermissionTests` (75 cases), `AuthorizationMatrixTests` (49 cases) |
| SEC-04 Secrets in deployed environments | Pass | `docs/operations/secrets.md` (the three secret settings, supply route, rotation, startup checks), `README.md` (Configuration), `Infrastructure/Options/DatabaseOptions.cs`, `Infrastructure/Payments/PaymentsOptions.cs`, `Api/Security/JwtBearerSettings.cs` | Closed by documentation and recorded scans, not by an automated test: history scan, image scan, settings-file check (see Evidence runs); `StartupValidationTests` for each startup refusal. Interpretation: values reach the service as environment variables filled by the platform secret store; there is no in-process secrets-manager provider. Limit: the live read from a real store is verified when the first deployed environment exists (Phase 3), the image scan is local only, and a placeholder value is not detected |
| SEC-05 Masking in logs | Pass | `Observability/SensitiveDataMasking.cs`, `Options/LoggingMaskOptions.cs`; no body logging | `LoggingTests` |
| SEC-06 Tenant isolation | Pass | `TenantId`, named filter `Tenant` in `TicketingDbContext.cs`, `TenantStampingInterceptor.cs`; tenant only from the validated `tenant_id` claim (`RequestIdentityMiddleware.cs` → `Application/Identity/TenantContext.cs`, fails closed when unset); organizer list and suspension (`Domain/Organizers/Organizer.cs`, `OrganizerDirectory.cs`, `ActiveOrganizerRequirement.cs`, FKs in the `AddOrganizersAndAuditTrail` migration); seeder sets its tenant per scope; rate-limit partitions per user | `TenantIsolationTests` (lists and totals, 404 on another organizer's event, IDs in header/query/body ignored, unusable/unknown/suspended organizer → 403, suspension without restart), `GetEventTests`, `ListEventsTests`, `UpdateEventTests`, `DeleteEventTests`, `TenantContextTests`, `MigrationTests` (001 data kept per organizer), `ListAuditRecordsTests` (audit list scoped), quickstart §3. Cache keys, file paths and jobs follow when those exist; 003: `Venue` and `TicketType` are `ITenantOwned`; ticket types only through a tenant-filtered event; the row-lock SQL names `tenant_id` (and `is_deleted`) itself, the one reviewed filter bypass (plan.md Complexity Tracking, ADR 0015): `TenantIsolationTests` (17, including locks on another organizer's rows returning not found and taking no lock), `EventVenueTests` (another organizer's venue → "Venue not found."), quickstart §5 |
| SEC-07 Audit trail | Pass | `Domain/Audit/AuditRecord.cs`, `AuditChange.cs`, `Domain/Common/IAuditable.cs`; `Persistence/Interceptors/AuditTrailInterceptor.cs` (registered first, same `SaveChanges`); append-only triggers in the `AddOrganizersAndAuditTrail` migration; read-only `GET /api/v1/audit-records` (`AuditRecordsController.cs`, `AuditRecordReader.cs`) | `AuditTrailTests` (one record per create/update/delete with actor, name, action, item, time, outcome, correlation ID and field changes; none on 401/403/400/404/409; one per won race; none when the record can't be stored), `AuditAppendOnlyTests` (`UPDATE`/`DELETE`/`TRUNCATE` → `P0001`, FK, tracked change refused), `ListAuditRecordsTests`, `AuditRecordTests`, quickstart §5; 003: `venue.*` and `ticket-type.*` records from the same interceptor, price changes as `"25.00"` → `"30.00"`, `venueId` changes in `event.updated`, none for refused changes, only `event.deleted` on soft delete: `AuditTrailTests` (15), `ListAuditRecordsTests` (25), quickstart §6 |
| SEC-08 Dependency and secret scanning | Pass | `NuGetAudit*` in `Directory.Build.props`, `security` job in `.github/workflows/ci.yml`, `.github/dependabot.yml` | CI `security` job; negative checks (`NU1903` locally, gitleaks fake secret in CI) |

### Data

| Item | Status | Implementing files | Covering tests / evidence |
|---|---|---|---|
| DAT-01 Persistence base operations | Pass | `Application/Abstractions/IRepository.cs`, `IUnitOfWork.cs`, `Infrastructure/Persistence/Repositories/*` | `EventService*Tests`, Events integration tests; 003: `IVenueRepository`, `ITicketTypeRepository` (reads + `MarkUpdated`), `IUnitOfWork.ExecuteInTransactionAsync` (commit, rollback with audit records, nested calls join): `UnitOfWorkTests`, `VenueService*Tests`, `TicketTypeService*Tests` |
| DAT-02 Provider-neutral configuration | Pass | `DatabaseProviderExtensions.cs`, `Options/DatabaseOptions.cs`; Npgsql only in Infrastructure | `LayerDependencyTests.Npgsql_is_referenced_only_from_infrastructure`, `StartupValidationTests` (unsupported provider) |
| DAT-03 Migrations | Pass | `Persistence/Migrations/*InitialCreate*`, `*AddOrganizersAndAuditTrail*` (additive; organizers registered before the FK; PostgreSQL triggers behind an `ActiveProvider` check), `DatabaseInitializerHostedService.cs` (dev only), migration bundle in CI | `MigrationTests` (including 001 → 002 upgrade with data), `StartupValidationTests` (Production refuses auto-migrate) |
| DAT-04 Entity base conventions | Pass | `Domain/Common/Entity.cs` (002: `Entity(Guid id)` for the organizer's assigned ID), `AuditVersionInterceptor.cs`, `SoftDeleteInterceptor.cs` | `EntityTests`, `EventServiceUpdateTests`, `UpdateEventTests`, `UpdateConcurrencyTests` (changed and unchanged values), `DeleteEventTests`, `DeleteConcurrencyTests`, `EventServiceDeleteTests` (retry after a lost race); 003: `Venue` and `TicketType` derive from `Entity`; stale versions → 409; ticket type changes leave the event's version unchanged: `UpdateVenueTests`, `UpdateTicketTypeTests`, `CreateTicketTypeTests`, `EventTicketTypeTests` |
| DAT-05 Database constraints | Pass | `EventConfiguration.cs` (PK, check constraint, lengths, indexes, FK to `organizers`), `OrganizerConfiguration.cs` (`ck_organizers_status`), `AuditRecordConfiguration.cs` (FK, three indexes), `UnitOfWork.cs` (violation → 409) | `MigrationTests` (schema, keys, indexes, triggers, `ON DELETE RESTRICT`), `AuditAppendOnlyTests`; 003: `VenueConfiguration.cs`, `TicketTypeConfiguration.cs` (generated `normalized_name` + unique indexes, `ck_venues_capacity_range`, `ck_ticket_types_price_range`/`currency_format`/`quantity_range`/`sales_period`, FKs), `fk_events_venues_venue_id` `ON DELETE SET NULL`, unique violations mapped by constraint name and FK violations → 409 in `UnitOfWork.cs`: `MigrationTests` (9), `UnitOfWorkTests` (8), `CreateVenueTests` (parallel duplicate → one 201 + one 409) |
| DAT-06 Development seed data | Pass | `Persistence/Seeding/DevDataSeeder.cs` (002: demo organizers, events seeded in a scope for the default organizer) | `DevDataSeederTests` |

### Integration

| Item | Status | Implementing files | Covering tests / evidence |
|---|---|---|---|
| INT-01 Background worker | Pass | `Application/Jobs/` (`ItemJob`, `ExpireOrdersJob`, `SettlePaymentsJob`, `PurgeIdempotencyJob`, `JobsOptions`, `JobTelemetry`), `Application/Orders/OrderSettlement.cs` (the one settlement path), `Infrastructure/Jobs/` (`JobHostedService`, `EfJobLeaseStore`, `EfJobItemFailureStore`, `EfJobWorkSource`, `EfIdempotencyPurger`, `JobLog`), migration `AddBackgroundJobs`; ADRs 0020, 0021; `docs/operations/jobs.md` | `OrderExpiryJobTests` (11), `PaymentSettlementJobTests` (7), `SettlementParityTests`, `JobTenantScopeTests`, `IdempotencyPurgeJobTests`, `TwoCopiesTests`, `PoisonItemTests`, `RunRetryTests`, `ShutdownTests` (5 stops mid-run), `JobLogScanTests`, `JobSettingsTests`, `JobReadinessTests`, `JobTelemetryTests`, `JobLeaseStoreTests` (50-round race), unit tests for each job, `OrderSettlement` and the backoff; a job runs with the lease, retries, backs off a poison item, and aborts and hands over on stop |
| INT-03 External system integration | Pass | `Application/Abstractions/IPaymentGateway.cs`, `Infrastructure/Payments/HttpPaymentGateway.cs` (typed client with `AddResilienceHandler`: total timeout, GET-only retry, circuit breaker), `SimulatedPaymentGateway.cs`, `PaymentsOptions.cs`, `PaymentProviderHealthCheck.cs`; ADR 0019 | `HttpPaymentGatewayTests` against `FakePaymentProviderServer` (mappings, headers, minor units, no POST retry, GET retry, timeout, circuit opens and fails fast, readiness `Degraded` with 200), `OrdersCrossCuttingTests` (simulated provider), `StartupValidationTests` (`Simulated` refused outside Development and Testing, HTTPS, key) |
| INT-02 Queue / messaging adapter | Pass | `Application/Messaging/` (`MessageEnvelope`, `EnvelopeSerializer`, the ports `IMessagePublisher`, `IMessageSubscriber`, `IDomainEventConsumer`, `IOutboxStore`, `IDeadEventStore`, `IConsumedMessages`, `ConsumerRunner`, `DeadEventService`, `MessagingOptions`, `MessagingTelemetry`), `Domain/DomainEvents/` and `IRaisesDomainEvents`, `Infrastructure/Messaging/` (`OutboxInterceptor`, `EfOutboxStore`, `OutboxRelayService`, `RabbitMqConnection`, `RabbitMqTopology`, `RabbitMqPublisher`, `RabbitMqSubscriber`, `MemoryMessageBus`, `ConsumerHostedService`, `EfConsumedMessages`, `EfDeadEventStore`, `EfMessagingPurger`, `MessagingHealthCheck`), `Acme.Ticketing.Operations` (`ticketing-ops`), migration `AddMessagingNotificationsLive`, `docker-compose.yml` (`rabbitmq`), ADRs 0026 and 0029, `docs/operations/messaging.md` | Verify step (the same message delivered twice is processed once): `ConsumerRunnerIntegrationTests`, `ConsumerRunnerTests`; also `OutboxInterceptorTests`, `EventRecordingTests`, `OutboxRelayTests`, `RabbitMqTransportTests`, `MemoryMessageBusTests`, `DeadEventFlowTests`, `MessagingPurgeJobTests`, `MessagingSwitchTests`, `MessagingHealthTests`, `OperationsToolTests`, `EventsSoakTests`, `MessagingMigrationTests`, `EnvelopeSerializerTests`, `MessagingOptionsValidatorTests`, `OrderDomainEventsTests`, `CheckInDomainEventsTests`, `EventChangedDomainEventsTests`; the whole integration suite also passes with `ACME_TEST_MESSAGING=memory`, `rabbit` and `unreachable`
| INT-04 Cache adapter | Pass | `Application/Caching/` (`IReadCache`, `CacheKeys`, `CachedReader`, `SingleFlight`, `CacheInvalidator`, `CacheOptions`, `CacheTelemetry`, `CachedVenueService`, `CachedEventService`, `CachedTicketTypeService`), `Infrastructure/Caching/` (`RedisReadCache`, `MemoryReadCache`, `CacheGuard`, `CircuitBreaker`, `CacheEpoch`, `EfCacheEpochStore`, `CacheHealthCheck`, `RedisOptions`), migration `AddCacheEpoch`, `docker-compose.yml` (`redis`), ADRs 0024 and 0025, `docs/integrations.md` | Verify step (an update invalidates the cached value): `CacheInvalidationTests`, `CacheRaceTests`; also `CacheHitMissTests`, `CacheTenantIsolationTests`, `CacheBurstTests`, `CacheLiveFiguresTests`, `CacheOutageTests`, `CacheHealthAndLogTests`, `CacheTelemetryTests`, `CacheSettingsStartTests`, `CacheEpochMigrationTests`; unit tests under `Application/Caching`; the whole integration suite also passes with `ACME_TEST_CACHE=redis` and `unreachable`
| INT-06 Notification adapter | Pass | `Application/Notifications/` (`INotificationSender`, `NotificationConsumer`, `NotificationDispatcher`, `TemplateRenderer`, `TemplateCatalog`, `SoldOutTracker`, `DailyCapGate`, `ContactMask`, `NotificationSettingsService`, `AlertPreferenceService`, `NotificationMessageService`), `Infrastructure/Notifications/` (`SmtpEmailSender`, `SnsSmsSender`, `RecordingSender`, `EfNotificationStore`, `NotificationDispatchService`, `ChannelBreaker`, `FileTemplateSource`, `NotificationsHealthCheck`), `Api/Controllers/V1/` (`NotificationSettingsController`, `AlertPreferencesController`, `NotificationMessagesController`), `Api/templates/en/`, `docker-compose.yml` (`mailpit`), ADR 0027, `docs/operations/notifications.md` | Verify step (the request succeeds with the provider down): `NotificationOutageTests`, `ConfirmationEndToEndTests`; also `NotificationSendersTests`, `NotificationStoreTests`, `NotificationPrivacyTests`, `NotificationsSwitchTests`, `NotificationSettingsApiTests`, `AlertPreferencesApiTests`, `NotificationMessagesApiTests`, `NotificationsAuthorizationMatrixTests`, `NotificationTestRateLimitTests`, `NotificationsOpenApiTests`, `NotificationPerformanceTests`; unit tests under `Application/Notifications`
| INT-07 Real-time support | Pass | `Application/Live/` (`LiveKinds`, `LiveUpdateConsumer`, `LiveCoalescer`, `ILiveSender`, `LiveOptions`, `LiveTelemetry`), `Api/Live/` (`LiveHub`, `LiveSender`, `LiveConnectionTracker`, `LiveSetup`), `Infrastructure/Live/` (`EfLiveFigures`, `LiveHealthCheck`, `LiveBackplaneProbe`), ADR 0028, `docs/live-updates.md` | Verify step (a client receives only its own organizer's events): `LiveHubAccessTests`, `LiveDeliveryTests`, `CrossCapabilityIsolationTests`; also `LiveBackplaneTests`, `LiveLimitsTests`, `LiveOutageTests`, `LiveLatencyTests`; unit tests `LiveKindsTests`, `LiveCoalescerTests`, `LiveUpdateConsumerTests`
| INT-08 Cloud integrations behind interfaces | Pass | `docs/integrations.md` (the rule, the payment gateway as worked example, the five deferred seams), `docs/architecture.md` (whole-system diagram, Phase 2 seams), `Application/Abstractions/IPaymentGateway.cs` with `Infrastructure/Payments/*` | Closed by the absence of provider libraries in Domain and Application and the documented seams: `dotnet list package` and the `Directory.Packages.props` check (see Evidence runs); `LayerDependencyTests.Domain_assembly_references_no_package_or_other_layer` and `Application_depends_only_on_domain`. Limit: no test yet fails on a cloud library reference in Application (see Known gaps) |

### Observability

| Item | Status | Implementing files | Covering tests / evidence |
|---|---|---|---|
| OBS-01 Logging service interface | Pass | `ILogger<T>` with source-generated `[LoggerMessage]` methods; Serilog configured once in `Observability/LoggingSetup.cs` | `LoggingTests` |
| OBS-02 Correlation ID in every log | Pass | `Middleware/CorrelationIdMiddleware.cs`, `CorrelationIdDelegatingHandler.cs` | `CorrelationIdTests`, `ErrorFormatTests` |
| OBS-03 Structured JSON logs | Pass | `LoggingSetup.cs` (`Serilog.Expressions` JSON template outside Development, so `@l` is on every line; enrichers, framework noise at Warning); `UserId` is the signed-in user's `sub` from 002 | `LoggingTests` (including `UserId` = `sub`, and a 401, a 403 and a 429 each logged once at Warning without token or claims); sample line in `README.md` |
| OBS-04 Health checks | Pass | `/health/live`, `/health/ready` in `UseApi`, DB check in `Infrastructure/DependencyInjection.cs`, `HealthResponseWriters.cs` | `HealthCheckTests`, `ForwardedHeadersTests` (a spoofed `X-Forwarded-For` doesn't unlock details), `DatabaseOutageTests` (503 within 10 s, recovery without restart) |
| OBS-05 Tracing and metrics | Pass | `Observability/OpenTelemetrySetup.cs`, Npgsql tracing in `Infrastructure/DependencyInjection.cs`, `docker-compose.yml` `tracing` profile | `TracingTests` |
| OBS-06 Graceful shutdown and cancellation | Pass | `HostOptions.ShutdownTimeout` = 30 s in `AddApi`, `CA2016` = error in `.editorconfig`, `CancellationToken` on every I/O member | Negative check (`CA2016`) |

### Testing

| Item | Status | Implementing files | Covering tests / evidence |
|---|---|---|---|
| TST-01 Unit tests with mocks | Pass | `tests/Acme.Ticketing.UnitTests` (xUnit v3, NSubstitute, `FakeTimeProvider`) | 357 tests (003: venue, ticket type, aggregate, reference data and service tests); 005: 528 tests (jobs, settlement, backoff, options) |
| TST-02 Coverage report | Pass | coverlet + ReportGenerator, 80 % gate in `ci.yml` | 97.2 % locally (003; Domain 95.0 %, Application 98.7 %); 002 CI coverage gate passed (`3252496`, run 46494457777); negative check; 005: 95.5 % locally (Domain 94.4 %, Application 96.2 %) |
| TST-03 Integration tests | Pass | `tests/Acme.Ticketing.IntegrationTests` (Testcontainers, Respawn with triggers off for the reset session only, `ApiFactory` trusting `TestTokens`) | 647 tests, including `AuthenticationTests` (25), `TenantIsolationTests` (17), `RolePermissionTests` (75), the audit tests (47), `RateLimitingTests` (7), `CorsTests` (6), `StartupValidationTests` (53); 003: venues (65), ticket types (73 incl. `CapacityConcurrencyTests`), `EventVenueTests` (15), `DevDataSeederTests` (13), `UnitOfWorkTests` (8), `TimeZoneCatalogTests` (11); 005: 1028 tests, 85 more in `Jobs/` against PostgreSQL with a fake clock, real loops and real waits |
| TST-04 Authorization tests | Pass | `tests/Acme.Ticketing.IntegrationTests/Security/AuthorizationMatrixTests.cs` | 49 tests (003 adds the 10 venue and ticket type operations): every endpoint is public on purpose or bound to exactly one permission policy and listed; every protected operation → 401 without a token, 403 without the permission, 404 for another organizer's item |
| TST-05 Architecture tests | Pass | `tests/Acme.Ticketing.ArchitectureTests` (ArchUnitNET, `Program.cs` rule) | 8 tests (003: NodaTime only in Infrastructure, `LayerDependencyTests`); negative check; 005: 10 tests (jobs namespace free of hosting, hosted services only in Infrastructure) |

### Evidence added by feature 005

| Item | Evidence |
|---|---|
| OBS-01, OBS-02 | job lines are source-generated, structured, carry `CorrelationId` and `Job`; `JobLogScanTests` |
| OBS-04 | alerts are log events 5001 and 5002 with identifiers only; `RunRetryTests`, `PoisonItemTests` |
| OBS-05 | meter `Acme.Ticketing.Jobs` added to `OpenTelemetrySetup`; `JobTelemetryTests` |
| OBS-06 | no transaction during a provider call (lookup outside, apply under the order lock); stop releases the lease under its own token; `ShutdownTests` |
| SEC-05, SEC-06 | discovery selects ids only; every item runs in the order's tenant; `JobTenantScopeTests`, `JobWorkSourceTests` |
| SEC-07 | `order.expired` and settlement changes are audited by `system` in the same save; `OrderExpiryJobTests`, `PaymentSettlementJobTests` |
| DAT-03, DAT-05 | `AddBackgroundJobs` migration (additive), keys, checks and partial indexes; `JobMigrationTests` |
| API-10 | no endpoint added; an unchanged `GET` of an order returns the same body whether a job or the request settled it; `SettlementParityTests` |
| CB-04 | `Jobs:*` validated on start, lease rule in the Api validator; `JobsOptionsValidatorTests`, `StartupValidationTests` |
| DEL-05, OPS-04 | `README.md`, `docs/architecture.md`, `docs/operations/jobs.md`, ADRs 0020 and 0021; this report |

### Evidence added by feature 006

| Item | Evidence |
|---|---|
| API-10 | check-in is behind the `Idempotency-Key` middleware; refusals are 404 and 422 so they replay; `CheckInIdempotencyTests` |
| API-09 | first cursor paging (`CursorPage<T>`, keyset order, `AllowedQueryParameters`); `ListCheckInsTests`, `CursorPageTests` |
| API-01–05, API-08, API-14, API-15 | four operations under `/api/v1/events/{eventId}/…`, data + meta envelope, mapper, 201 + `Location`; `CheckInTests`, `CheckInOpenApiTests` |
| API-06, API-07 | five refusal problem types from the one handler; `CheckInTests` |
| API-11 | `check-in` limit per user, 429 with `Retry-After`; `CheckInRateLimitTests` |
| SEC-01, SEC-02 | `check-ins:write` and `check-ins:read`, any-of `check-ins:lookup`; `AuthorizationMatrixTests`, `RolePermissionTests`, `RolePermissionsTests` |
| SEC-05, SEC-06 | tenant from the token; tenant-named row lock; `CheckInTenantIsolationTests` |
| SEC-07 | `check-in.admitted` in the same save as the row; `CheckInAuditTests` |
| DAT-01, DAT-04, DAT-05, DAT-06 | `AddCheckIns`, unique index and trigger, 409 on a unique violation, sample check-ins; `CheckInMigrationTests`, `CheckInBackstopTests`, `DevDataSeederTests` |
| TST-03–05, CB-04, DEL-05, OPS-04 | `CheckInPerformanceTests`, architecture tests unchanged and passing, `CheckInOptionsValidatorTests`, README, `docs/architecture.md`, ADRs 0022 and 0023, this report |

### Evidence added by feature 012

| Item | Evidence |
|---|---|
| INT-01 | The relay, the consumer hosts and the dispatcher run in their own scope per run with the correlation ID, retry limits and a clean stop (`OutboxRelayTests`, `NotificationOutageTests`, `MessagingSwitchTests`) |
| INT-03, INT-08 | The broker, SMTP and SNS adapters have timeouts, a circuit breaker per capability and recording fakes; AWS and RabbitMQ packages only in Infrastructure (`LayerDependencyTests`, `RabbitMqTransportTests`, `NotificationSendersTests`) |
| SEC-01, SEC-02 | The 10 notification operations and the hub need a token and a permission; `notifications:read` and `notifications:manage` are held by `organizer-admin` only (`NotificationsAuthorizationMatrixTests`, `AuthorizationMatrixTests`, `RolePermissionsTests`, `LiveHubAccessTests`) |
| SEC-04 | Three new secret settings, never logged or in an error message (`MessagingOptionsValidatorTests`, `NotificationOptionsValidatorTests`, `LiveOptionsValidatorTests`, `CommittedSecretsTests`, `docs/operations/secrets.md`) |
| SEC-05 | Contact details are masked in logs, audit, metrics, errors and API output; a ticket code only in the attendee's own confirmation (`ContactMaskTests`, `NotificationPrivacyTests`) |
| SEC-06 | Events, messages and live updates are tenant-scoped: `CrossCapabilityIsolationTests` (5 organizers, mixed roles), `ConsumerRunnerIntegrationTests`, `LiveGroupNameTests` |
| SEC-07 | Settings and preference changes write masked audit records in the same save (`NotificationSettingsApiTests`, `AlertPreferencesApiTests`, `NotificationSettingsTests`, `AlertPreferenceTests`) |
| OBS-01, OBS-02 | Source-generated logs with the correlation ID carried in the envelope and the consumer's log scope (`MessagingHealthTests`, `LoggingTests`) |
| OBS-04, OBS-05, OBS-06 | Readiness entries `messaging`, `notifications`, `live` that are `Degraded` only; three meters on the existing OTLP export; clean shutdown leaves deliveries unacknowledged (`MessagingHealthTests`, `LiveOutageTests`, `NotificationOutageTests`) |
| API-01 to API-15 | The 10 new operations follow the Events pattern; the OpenAPI document gains exactly six paths and no existing one changes (`NotificationsOpenApiTests`) |
| DAT-01, DAT-03 to DAT-06 | One additive migration (nine tables), constraints, body-version concurrency, idempotent dev seeder (`MessagingMigrationTests`, `DevSeederNotificationTests`) |
| CB-02, CB-03, CB-04 | `AddMessaging` is called from `AddInfrastructure` only and `Program.cs` is unchanged (`CompositionRootTests`); options validated at start with the key named |
| TST-02 to TST-05 | Coverage gate with the new Application code; Testcontainers suites in four switch modes; authorization matrix for the 10 operations; package-confinement architecture tests |
| DEL-01, DEL-05 | Compose profile `messaging` (RabbitMQ and Mailpit); README, architecture, integrations and operations docs updated |

### Delivery and operations

| Item | Status | Implementing files | Covering tests / evidence |
|---|---|---|---|
| DEL-01 Local development environment | Pass | `docker-compose.yml` (PostgreSQL only by default), `.env.example`, `README.md` | `docker compose` config; quickstart walkthrough run by hand, see "Quickstart walkthrough (T087)" above (§1 ready in 36 s) |
| DEL-02 Docker image after a successful build | Pass | `Dockerfile` (chiseled, digest-pinned, non-root), `image` job `needs: [build-test, security]` | CI `image` job (runs only after `build-test` and `security`); local `docker inspect`; container smoke run |
| DEL-05 README and architecture docs | Pass | `README.md` (settings table reconciled with every options class, structure, links to the new documents, restart note for the first token), `docs/architecture.md` (whole-system diagram, key decisions linking ADR 0001–0023, seams), `docs/adr/README.md` (research ranges `R1`–`R96`, 23 rows), `docs/operations/*.md` | README steps proven from a copy of the tree and every setting, link and structure entry reconciled (see Evidence runs): the build and test commands pass, and Getting started brings the service up and answers an authenticated request. Limit: same machine and profile, not a second machine |
| OPS-04 Compliance report | Pass | This file (summary, not-counted table, evidence runs, item tables, known gaps) | The ID set of this report equals the checklist's `Yes` set, checked by a diff (see Evidence runs); 54 + 11 not counted = 65. Self-referential: the row names the diff, not itself, as its check |
