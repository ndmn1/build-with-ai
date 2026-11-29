using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Infrastructure.Options;
using Acme.Ticketing.Infrastructure.Persistence;
using Acme.Ticketing.Infrastructure.Persistence.Interceptors;
using Acme.Ticketing.Infrastructure.Persistence.Repositories;
using Acme.Ticketing.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Infrastructure;

/// <summary>The Infrastructure layer's single composition root (CB-03).</summary>
public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        // Typed, validated settings; an invalid value stops startup naming the key (CB-04).
        services.AddOptions<DatabaseOptions>()
            .Bind(configuration.GetSection(DatabaseOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<DatabaseOptions>, DatabaseOptionsValidator>();
        services.AddOptions<TenancyOptions>()
            .Bind(configuration.GetSection(TenancyOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<TenancyOptions>, TenancyOptionsValidator>();

        services.TryAddSingleton(TimeProvider.System);

        // Feature 002 swaps these two registrations for claims-based implementations (FR-040).
        services.AddScoped<ITenantContext, ConfiguredTenantContext>();
        services.AddScoped<ICurrentUser, SystemCurrentUser>();

        services.AddScoped<SoftDeleteInterceptor>();
        services.AddScoped<TenantStampingInterceptor>();
        services.AddScoped<AuditVersionInterceptor>();
        services.AddDbContext<TicketingDbContext>((sp, options) =>
        {
            options.UseConfiguredProvider(sp.GetRequiredService<IOptions<DatabaseOptions>>().Value);

            // Order matters: soft delete turns a delete into an update before tenant and audit stamping.
            options.AddInterceptors(
                sp.GetRequiredService<SoftDeleteInterceptor>(),
                sp.GetRequiredService<TenantStampingInterceptor>(),
                sp.GetRequiredService<AuditVersionInterceptor>());

            // The API's exception handler logs every failed request once, with its correlation ID, so
            // EF Core's own error events for the same failure are lowered to Debug (API-07).
            options.ConfigureWarnings(w => w.Log(
                (CoreEventId.SaveChangesFailed, LogLevel.Debug),
                (CoreEventId.QueryIterationFailed, LogLevel.Debug),
                (CoreEventId.OptimisticConcurrencyException, LogLevel.Debug),
                (RelationalEventId.CommandError, LogLevel.Debug),
                (RelationalEventId.ConnectionError, LogLevel.Debug)));
        });

        services.AddScoped(typeof(IRepository<>), typeof(Repository<>));
        services.AddScoped<IUnitOfWork, UnitOfWork>();

        services.AddHostedService<DatabaseInitializerHostedService>();

        return services;
    }
}
