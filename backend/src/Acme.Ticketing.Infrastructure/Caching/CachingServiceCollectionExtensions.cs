using Acme.Ticketing.Application.Caching;
using Acme.Ticketing.Infrastructure.Resilience;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Infrastructure.Caching;

/// <summary>
/// Registers the cache providers behind <see cref="IReadCache"/> (feature 011, CB-03). Nothing here reads settings while the service graph is
/// built: the provider is chosen when <see cref="IReadCache"/> is resolved, and the readiness check is added only when the cache is on, so a
/// cache that is off creates no client and needs no setting (FR-1114).
/// </summary>
public static class CachingServiceCollectionExtensions
{
    public static IServiceCollection AddReadCache(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<RedisOptions>().Bind(configuration.GetSection(RedisOptions.SectionName)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<RedisOptions>, RedisOptionsValidator>();

        services.AddSingleton<CircuitBreaker>();
        services.AddSingleton<LogRateLimiter>();
        services.AddSingleton<CacheGuard>();
        services.AddSingleton<ICacheEpochStore, EfCacheEpochStore>();
        services.AddSingleton<ICacheEpoch, CacheEpoch>();
        services.AddSingleton<RedisConnection>();
        services.AddScoped<RedisReadCache>();
        services.AddSingleton<MemoryReadCache>();
        services.AddSingleton<DisabledReadCache>();
        services.AddScoped<IReadCache>(sp =>
        {
            var cache = sp.GetRequiredService<IOptions<CacheOptions>>().Value;
            return !cache.Enabled
                ? sp.GetRequiredService<DisabledReadCache>()
                : cache.IsRedis ? sp.GetRequiredService<RedisReadCache>() : sp.GetRequiredService<MemoryReadCache>();
        });

        services.AddSingleton<CacheHealthCheck>();
        services.AddOptions<HealthCheckServiceOptions>().Configure<IOptions<CacheOptions>>((health, cache) =>
        {
            if (cache.Value.Enabled)
            {
                health.Registrations.Add(new HealthCheckRegistration(
                    CacheHealthCheck.Name,
                    sp => sp.GetRequiredService<CacheHealthCheck>(),
                    failureStatus: null,
                    tags: [DependencyInjection.ReadyTag]));
            }
        });

        services.AddHostedService<CacheStartupHostedService>();
        return services;
    }
}

/// <summary>Logs how the cache starts and, for Redis, makes the connection in the background of start. It never stops the service from starting.</summary>
internal sealed class CacheStartupHostedService(
    IOptions<CacheOptions> options,
    RedisConnection connection,
    IHostEnvironment environment,
    ILogger<CacheStartupHostedService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var cache = options.Value;
        if (!cache.Enabled)
        {
            return;
        }

        CacheLog.Enabled(logger, cache.Provider, cache.TtlSeconds, cache.OperationTimeoutMilliseconds);
        if (cache.IsRedis)
        {
            await connection.StartAsync();
        }
        else if (!environment.IsDevelopment())
        {
            CacheLog.MemoryProviderOutsideDevelopment(logger);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
