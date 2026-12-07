using Acme.Ticketing.Application.Live;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Acme.Ticketing.Infrastructure.Live;

/// <summary>
/// Readiness of live updates (contracts/telemetry.md): <c>Healthy</c>, or <c>Degraded</c> when the backplane cannot be reached or the last
/// send to it failed. Never <c>Unhealthy</c>: every request is served as before while updates wait. Registered only while <c>Live:Enabled</c>.
/// </summary>
public sealed class LiveHealthCheck(ILiveBackplaneProbe probe, LiveState state) : IHealthCheck
{
    public const string Name = "live";

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var reachable = await probe.IsReachableAsync(cancellationToken);
        return reachable && !state.BackplaneFailing
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Degraded("The live update backplane is not reachable; updates are dropped until it returns.");
    }
}
