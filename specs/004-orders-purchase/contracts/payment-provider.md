# Contract: Sandbox payment provider (outbound)

**Feature**: 004-orders-purchase · checklist `INT-03` · configuration `B03` (*Sample HTTP client
integration*)

The service is the **client** of this API. It is a provider-neutral sandbox contract, modelled on
common token-based payment APIs; a named provider would get its own adapter behind the same
`IPaymentGateway` interface (research R58). `HttpPaymentGateway` implements it, and
`SimulatedPaymentGateway` reproduces its behaviour in memory for Development and tests.

## Common

- Base URL: `Payments:BaseUrl`. Authentication: `Authorization: Bearer <Payments:ApiKey>`.
- `X-Correlation-ID` is forwarded on every call.
- Mutating calls send `Idempotency-Key: <payment attempt ID>`. The provider returns the original
  result for a repeated key and never creates a second charge or refund for it.
- Amounts are integers in minor units (`7500` = 75.00 EUR, `1500` = 1500 JPY).
- Timeout: `Payments:TimeoutSeconds` (10) in total. GET calls are retried (3 attempts, exponential
  back-off within the total timeout); POST calls are not retried by the client. A circuit breaker
  opens after `FailureRatio` of calls fail in its sampling window and stays open for
  `BreakDurationSeconds`.

## `POST /v1/charges`

```json
{ "amount": 7500, "currency": "EUR", "token": "tok_sandbox_success", "reference": "<order ID>" }
```

| Provider answer | Mapped to |
|---|---|
| `201 { "id": "ch_sbx_…", "status": "succeeded" }` | `Succeeded(reference)` |
| `201 { "id": "ch_sbx_…", "status": "declined", "declineCode": "insufficient_funds", "declineMessage": "Insufficient funds." }` | `Declined(reason)` |
| `400 { "error": "invalid_token" \| "token_expired" \| "token_used" }` | `Rejected(reason)` |
| 401/403 (bad API key) | `PaymentProviderUnavailableException` + error log (configuration problem) |
| 408, 429, 5xx, timeout, network error, open circuit | `PaymentProviderUnavailableException` → outcome `unknown` |

## `GET /v1/charges/by-key/{idempotencyKey}`

| Answer | Mapped to |
|---|---|
| `200 { "id", "status": "succeeded" \| "declined", … }` | `Succeeded` / `Declined` |
| `404` | `NotFound` (no charge was created for this key) |
| 5xx, timeout | `PaymentProviderUnavailableException` (outcome stays `unknown`) |

## `POST /v1/refunds`

```json
{ "chargeId": "ch_sbx_…", "amount": 7500, "currency": "EUR", "reference": "<order ID>" }
```

| Answer | Mapped to |
|---|---|
| `201 { "id": "re_sbx_…", "status": "succeeded" }` | `Succeeded(reference)` |
| `201 { "id": "re_sbx_…", "status": "declined", "declineMessage": "…" }` | `Declined(reason)` |
| 5xx, timeout | `PaymentProviderUnavailableException` → `unknown` |

## `GET /v1/refunds/by-key/{idempotencyKey}`

Same shape as the charge lookup.

## Decline reasons

`declineMessage` is cut to 200 characters (`Payment.DeclineReason`). An empty or missing message
maps to "The payment was declined." for charges and "The refund was declined." for refunds.

## Sandbox test tokens (`SimulatedPaymentGateway` and the test fake server)

| Token | Behaviour |
|---|---|
| `tok_sandbox_success` | charge succeeds |
| `tok_sandbox_decline_insufficient_funds` | declined, "Insufficient funds." |
| `tok_sandbox_decline_card_declined` | declined, "The card was declined." |
| `tok_sandbox_invalid` | 400 `invalid_token` |
| `tok_sandbox_slow` | the charge is created, but the answer comes after the timeout (outcome unknown; lookup finds it). The simulated provider really waits `Payments:SimulatedSlowDelayMilliseconds` before the call fails (default `Payments:TimeoutSeconds` + 1 s; tests use 0 or a short delay) |
| `tok_sandbox_unavailable` | 503, no charge created (lookup → 404) |

Refunds succeed in the simulator unless a test scripts a decline or an outage.
