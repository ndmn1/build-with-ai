using Acme.Ticketing.Application.Notifications;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Acme.Ticketing.Infrastructure.Notifications;

/// <summary>
/// Readiness of the notification channels (contracts/telemetry.md): <c>Healthy</c>, or <c>Degraded</c> while a channel's last provider
/// call failed or its breaker is not closed. Never <c>Unhealthy</c>: the service is correct while messages wait. Registered only while
/// <c>Notifications:Enabled</c>.
/// </summary>
public sealed class NotificationsHealthCheck(ChannelBreaker breaker, ChannelRegistry channels) : IHealthCheck
{
    public const string Name = "notifications";

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var degraded = channels.Channels.Where(breaker.IsDegraded).ToList();
        return Task.FromResult(degraded.Count == 0
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Degraded($"A notification channel is not answering ({string.Join(", ", degraded)}); messages wait."));
    }
}
