namespace Acme.Ticketing.Api.Idempotency;

/// <summary>
/// Endpoint metadata: the action needs an <c>Idempotency-Key</c> header, and <see cref="IdempotencyMiddleware"/> replays its
/// stored response for a repeated request (API-10, contracts/idempotency.md).
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class IdempotentAttribute : Attribute;
