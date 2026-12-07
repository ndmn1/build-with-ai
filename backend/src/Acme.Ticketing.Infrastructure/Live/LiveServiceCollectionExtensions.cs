using Acme.Ticketing.Application;
using Acme.Ticketing.Application.Live;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Infrastructure.Live;

/// <summary>Stands in for the hub in a process that has none (the operations tool): every update is a dropped one, never an error.</summary>
internal sealed class NoHubLiveSender : ILiveSender
{
    public Task<LiveSendResult> SendAsync(LiveUpdate update, CancellationToken cancellationToken) => Task.FromResult(LiveSendResult.Timeout);

    public Task<LiveSendResult> SendResyncAsync(Guid tenantId, DateTimeOffset asOf, CancellationToken cancellationToken) => Task.FromResult(LiveSendResult.Timeout);
}

/// <summary>Writes the start lines of live updates and warms the backplane probe. Does nothing while <c>Live:Enabled</c> is false.</summary>
internal sealed class LiveHostedService(IOptions<LiveOptions> options, LiveBackplaneProbe probe, ILogger<LiveHostedService> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var live = options.Value;
        if (!live.Enabled)
        {
            return Task.CompletedTask;
        }

        LiveLog.Enabled(logger, live.Backplane.Provider, true);
        if (live.Backplane.IsRedis)
        {
            probe.Warm();
        }
        else
        {
            LiveLog.NoBackplane(logger);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>
/// Registers live updates' share of Infrastructure (feature 012, INT-07, CB-03), called from <c>AddMessaging</c>. Like messaging, nothing here
/// reads a setting while the service graph is built: the figures, the probe, the start log and the readiness check are registered always and
/// decide at run time from the validated <see cref="LiveOptions"/>. The hub, its sender and its backplane are registered by Api.
/// </summary>
public static class LiveServiceCollectionExtensions
{
    public static IServiceCollection AddLive(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddLiveApplication();
        services.AddScoped<ILiveFigures, EfLiveFigures>();
        services.TryAddSingleton<ILiveSender, NoHubLiveSender>();
        services.AddSingleton<LiveBackplaneProbe>();
        services.AddSingleton<ILiveBackplaneProbe>(sp => sp.GetRequiredService<LiveBackplaneProbe>());
        services.AddHostedService<LiveHostedService>();

        services.AddSingleton<LiveHealthCheck>();
        services.AddOptions<HealthCheckServiceOptions>().Configure<IOptions<LiveOptions>>((health, live) =>
        {
            if (live.Value.Enabled)
            {
                health.Registrations.Add(new HealthCheckRegistration(
                    LiveHealthCheck.Name,
                    sp => sp.GetRequiredService<LiveHealthCheck>(),
                    failureStatus: null,
                    tags: [DependencyInjection.ReadyTag]));
            }
        });
        return services;
    }
}
