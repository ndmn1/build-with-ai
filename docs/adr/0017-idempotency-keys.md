# 0017. Idempotency keys as a middleware over a committed claim row

- Status: Accepted
- Date: 2026-12-04
- Feature: 004-orders-purchase
- Related: R57, R66; API-10, API07.IDEM; FR-308–FR-310; SC-302; contracts/idempotency.md

## Context

Placing an order, paying it and refunding it must never happen twice when a client repeats the request after a
timeout or a double click. `API-10` asks for replay of the stored response, 422 when the key is reused with a
different request, 409 while the first request still runs, and a 24 hour retention. The answer a client gets
the second time must be the same, refusals included ("not enough tickets", "payment declined").

## Decision

- An Api `IdempotencyMiddleware` handles endpoints marked `[Idempotent]`. It runs after `UseAuthorization()`, so
  401, 403 and 429 never use up a key.
- It checks the `Idempotency-Key` header (1–100 printable ASCII characters), fingerprints the request (SHA-256 over
  method, path and the canonical JSON body, with `paymentToken` removed so a retry with a new one-time token still
  matches) and **claims** the key through `IIdempotencyStore`.
- The claim is `INSERT … ON CONFLICT (tenant_id, caller_id, key) DO NOTHING`, committed on its own before any
  business work. A concurrent duplicate sees it at once and gets 409. An expired record or a lapsed lease
  (`Idempotency:LeaseSeconds`) is taken over by a conditional `UPDATE` on the row version, whose row count picks one
  winner.
- The response is buffered. An exception is handed to the central `GlobalExceptionHandler`, so the stored body is the
  same ProblemDetails a client would get. 2xx and 4xx responses except 409 are stored; 409, 5xx and a client that
  disconnected release the key, so a retry is processed again (the payment and refund paths make that retry safe, ADR 0019).
- Keys are scoped to `(tenant, caller)`. Orders also keep their request key: placing an order whose key already has an
  order placed within the retention period returns that order, which covers a crash between the business commit and the
  claim completion.

## Alternatives considered

- An MVC action filter: exceptions reach the central handler outside MVC, so stored refusals would be incomplete.
- Holding a transaction or advisory lock for the whole request: the payment path must commit "payment started"
  before it calls the provider, and a connection would be held during the call.
- A cache store: `INT-04` is Phase 2. `IIdempotencyStore` is the seam for a Redis implementation.

## Consequences

- The raw claim and takeover SQL names `tenant_id` itself (it can't use the EF query filter) and writes the id, version
  and stamps; this is the 003 entry in the plan's Complexity Tracking, extended.
- Expired rows are only reused by takeover. Feature 005 now purges them with the `idempotency-purge` job (ADR 0020): completed records whose `expires_at` has passed, and `in_progress` records whose lease ended more than one full `Idempotency:LeaseSeconds` ago, deleted in chunks of 500 using the `expires_at` index.
- Stored responses can hold the buyer's name and email, because a replay must be byte-identical (FR-309). This is a
  deliberate, contained use of personal data (FR-328, `SEC-05`): a stored response is only returned to the caller and
  organizer that created it (`IdempotencyTests.A_stored_response_is_never_returned_to_another_caller`), it expires after
  24 hours and is purged by the feature 005 job (rule above), the request body is stored only as a hash, and logs and audit records never hold
  it (`OrdersCrossCuttingTests.Sc_304_*`). Masking the stored body and rebuilding the buyer fields on replay was rejected:
  it would make the replay depend on the current order row and break "same response" if the order changed since.
