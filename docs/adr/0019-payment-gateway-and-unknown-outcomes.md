# 0019. Payment gateway, unknown outcomes and never charging twice

- Status: Accepted
- Date: 2026-12-04
- Feature: 004-orders-purchase
- Related: R58, R59, R60, R66; INT-03, B03, OBS-04, OBS-06; FR-311–FR-316, FR-320; SC-302, SC-303

## Context

Payments go through an external provider that can time out, fail or answer after the service gave up. A charge must
never happen twice, a charge must never be lost, and no transaction may stay open during a provider call. Configuration
(`B03`) asks for a sample HTTP client integration and names no provider.

## Decision

- Application interface `IPaymentGateway` (charge, refund and a lookup of each by provider key). Provider errors never
  leave Infrastructure as HTTP exceptions: a refused token is `Rejected`, and a timeout, 5xx, network error or open circuit is
  `PaymentProviderUnavailableException`.
- `HttpPaymentGateway` is a typed client for the provider-neutral contract in `contracts/payment-provider.md`, with
  Microsoft.Extensions.Http.Resilience: a total timeout, **retries for GET only**, and a circuit breaker. Amounts cross the
  interface as minor units. `SimulatedPaymentGateway` is the in-memory provider for Development and Testing and is refused
  elsewhere. The readiness check reports `payment-provider` as `Degraded` (never `Unhealthy`) while the circuit is open, without
  calling the provider.
- A payment runs in three steps. 1 (transaction): lock the order, start a `pending` attempt, commit. 2: call the provider
  outside any transaction, with the attempt's ID as the provider's idempotency key and a token that a client disconnect
  can't cancel. 3 (transaction): record the outcome. A refund works the same way.
- While the outcome is unknown the tickets stay held for a grace period after the hold end. The next access (a retry with the
  same key, a `GET` of the order, a cancel or a refund) resolves the attempt with a lookup by key. A retry with the same
  `Idempotency-Key` continues the same attempt with the same provider key, so the provider can't create a second charge. A new key
  while an attempt is unknown gets 409.
- A charge confirmed only after the grace period ended (late confirmation) leaves the order `expired` with no tickets, and the
  service refunds the charge at once (an automatic reversal, audited as `order.charge-reversed` by `system`). Two planning decisions
  beyond the first spec wording were accepted on 2026-12-03: this reversal, and refusing event deletion while a payment is in flight.
- Single-order `GET`s run the resolution. This is a deliberate exception to "GET is safe": without a background worker (feature
  005) an unknown payment would otherwise stay unsettled until someone paid, cancelled or refunded again. The `GET` starts no new
  action; it records what the provider already did, and every provider call reuses the attempt's key, so repeating it has no further
  effect.

## Alternatives considered

- Calling the provider inside the transaction: it holds row locks and a connection for up to the provider timeout.
- A fresh provider key per retry: a retry after a timeout could charge twice.
- A named provider SDK: configuration says "sample HTTP client integration"; choosing one needs a configuration change first.

## Consequences

- `HttpPaymentGatewayTests` prove the client against a fake server on a real socket; `PaymentFlowTests`-style integration tests cover
  decline, invalid token, slow, unavailable, same-key retry (one charge) and the late-confirmation reversal.
- Card data never reaches the service: only one-time tokens, which are not stored, logged or kept in a fingerprint.
