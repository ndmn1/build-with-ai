using Acme.Ticketing.Infrastructure.Resilience;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Acme.Ticketing.Infrastructure.Caching;

/// <summary>
/// Readiness of the cache (contracts/telemetry.md, research R107): <c>Degraded</c> while the circuit breaker is open and <c>Healthy</c>
/// otherwise, never <c>Unhealthy</c>, because the service is correct without the cache. It reads the breaker's state and does not call
/// the cache, so readiness stays fast.
/// </summary>
public sealed class CacheHealthCheck(CircuitBreaker breaker) : IHealthCheck
{
    public const string Name = "cache";

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(breaker.IsOpen
            ? HealthCheckResult.Degraded("The cache is not answering; reads use the database.")
            : HealthCheckResult.Healthy());
}
