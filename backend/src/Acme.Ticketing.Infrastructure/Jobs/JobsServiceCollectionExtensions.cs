using Acme.Ticketing.Application.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Infrastructure.Jobs;

/// <summary>Registers the job stores and one <see cref="JobHostedService"/> per job (research R68).</summary>
public static class JobsServiceCollectionExtensions
{
    public static IServiceCollection AddJobs(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddScoped<IJobLeaseStore, EfJobLeaseStore>();
        services.AddScoped<IJobItemFailureStore, EfJobItemFailureStore>();
        services.AddScoped<IJobWorkSource, EfJobWorkSource>();
        services.AddScoped<IIdempotencyPurger, EfIdempotencyPurger>();
        services.AddSingleton<ITenantScopeFactory, TenantScopeFactory>();
        services.AddSingleton<IJobEvents, JobEvents>();

        // Says at start which jobs are off (US4-1). Registered first, so the lines come before any run.
        services.AddHostedService<JobsStartupLogger>();

        // Each service decides at start from the validated options whether its job runs; the master switch and the
        // per-job switch both end the loop before it begins (FR-419, US4-1).
        AddJob<ExpireOrdersJob>(services, JobsOptions.OrderExpiryName, o => o.OrderExpiry);
        AddJob<SettlePaymentsJob>(services, JobsOptions.PaymentSettlementName, o => o.PaymentSettlement);
        AddJob<PurgeIdempotencyJob>(services, JobsOptions.IdempotencyPurgeName, o => o.IdempotencyPurge);
        return services;
    }

    private static void AddJob<TJob>(IServiceCollection services, string name, Func<JobsOptions, JobOptions> select)
        where TJob : IBackgroundJob =>
        services.AddSingleton<IHostedService>(sp => new JobHostedService(
            name,
            typeof(TJob),
            select,
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<IHostApplicationLifetime>(),
            sp.GetRequiredService<IOptions<JobsOptions>>(),
            sp.GetRequiredService<JobTelemetry>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<JobHostedService>>()));
}

/// <summary>Logs once at start that jobs are off in this instance, or which single jobs are switched off.</summary>
internal sealed class JobsStartupLogger(IOptions<JobsOptions> options, ILogger<JobsStartupLogger> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            JobLog.JobsDisabled(logger);
            return Task.CompletedTask;
        }

        LogIfOff(JobsOptions.OrderExpiryName, settings.OrderExpiry);
        LogIfOff(JobsOptions.PaymentSettlementName, settings.PaymentSettlement);
        LogIfOff(JobsOptions.IdempotencyPurgeName, settings.IdempotencyPurge);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private void LogIfOff(string name, JobOptions job)
    {
        if (!job.Enabled)
        {
            JobLog.JobDisabled(logger, name);
        }
    }
}
