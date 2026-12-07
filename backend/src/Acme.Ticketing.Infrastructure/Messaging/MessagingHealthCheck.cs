using Acme.Ticketing.Application.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Infrastructure.Messaging;

/// <summary>
/// Readiness of event messaging (contracts/telemetry.md): <c>Healthy</c>, or <c>Degraded</c> when the broker is not answering (the relay's last
/// publish failed, the circuit breaker is open or the transport reports its connection down) or the oldest unpublished row is older than
/// <c>Messaging:Outbox:LagWarnSeconds</c>. Never <c>Unhealthy</c>, because the service is correct while events wait in the outbox. Registered
/// only while <c>Messaging:Enabled</c>.
/// </summary>
public sealed class MessagingHealthCheck(IServiceScopeFactory scopes, MessagingState state, IOptions<MessagingOptions> options) : IHealthCheck
{
    public const string Name = "messaging";

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (state.Breaker.IsOpen || state.PublishFailing || state.TransportUnavailable)
        {
            return HealthCheckResult.Degraded("The message broker is not answering; events wait in the outbox.");
        }

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var stats = await scope.ServiceProvider.GetRequiredService<IOutboxStore>().PendingStatsAsync(cancellationToken);
            if (stats.OldestAge is { } age && age > TimeSpan.FromSeconds(options.Value.Outbox.LagWarnSeconds))
            {
                return HealthCheckResult.Degraded("The oldest unpublished event is older than the allowed lag.");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return HealthCheckResult.Degraded("The outbox could not be read.");
        }

        return HealthCheckResult.Healthy();
    }
}
