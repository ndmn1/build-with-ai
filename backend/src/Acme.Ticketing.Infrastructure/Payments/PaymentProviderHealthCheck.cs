using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Polly.CircuitBreaker;

namespace Acme.Ticketing.Infrastructure.Payments;

/// <summary>
/// Readiness of the payment provider (OBS-04, plan.md Constitution Check VI): <c>Degraded</c> while the payment client's
/// circuit is open, otherwise <c>Healthy</c>; never <c>Unhealthy</c>, so a provider outage shows in readiness without taking
/// the API out of rotation. It reads the circuit state and makes no call to the provider.
/// </summary>
public sealed class PaymentProviderHealthCheck(IOptions<PaymentsOptions> options, PaymentCircuitState circuit) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (options.Value.GetProviderKind() == PaymentProviderKind.Simulated)
        {
            return Task.FromResult(HealthCheckResult.Healthy("The simulated payment provider is in use."));
        }

        var state = circuit.Provider.CircuitState;
        return Task.FromResult(state is CircuitState.Open or CircuitState.Isolated
            ? HealthCheckResult.Degraded("The payment provider is failing; its circuit is open.")
            : HealthCheckResult.Healthy("The payment provider's circuit is closed."));
    }
}
