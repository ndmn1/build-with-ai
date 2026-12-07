using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Audit;
using Acme.Ticketing.Application.CheckIns;
using Acme.Ticketing.Application.Events;
using Acme.Ticketing.Application.Orders;
using Acme.Ticketing.Application.TicketTypes;
using Acme.Ticketing.Application.Venues;
using Acme.Ticketing.Infrastructure.Caching;
using Acme.Ticketing.Infrastructure.CheckIns;
using Acme.Ticketing.Infrastructure.Hosting;
using Acme.Ticketing.Infrastructure.Idempotency;
using Acme.Ticketing.Infrastructure.Jobs;
using Acme.Ticketing.Infrastructure.Messaging;
using Acme.Ticketing.Infrastructure.Options;
using Acme.Ticketing.Infrastructure.Payments;
using Acme.Ticketing.Infrastructure.Persistence;
using Acme.Ticketing.Infrastructure.Persistence.Interceptors;
using Acme.Ticketing.Infrastructure.Persistence.Organizers;
using Acme.Ticketing.Infrastructure.Persistence.Repositories;
using Acme.Ticketing.Infrastructure.Persistence.Seeding;
using Acme.Ticketing.Infrastructure.Tickets;
using Acme.Ticketing.Infrastructure.TimeZones;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using OpenTelemetry.Trace;

namespace Acme.Ticketing.Infrastructure;

/// <summary>The Infrastructure layer's single composition root (CB-03).</summary>
public static class DependencyInjection
{
    /// <summary>Health checks with this tag decide readiness (<c>/health/ready</c>).</summary>
    public const string ReadyTag = "ready";

    public const string DatabaseHealthCheckName = "database";

    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        // Typed, validated settings; an invalid value stops startup naming the key (CB-04).
        services.AddOptions<DatabaseOptions>()
            .Bind(configuration.GetSection(DatabaseOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<DatabaseOptions>, DatabaseOptionsValidator>();

        services.TryAddSingleton(TimeProvider.System);

        // IANA time zones from the embedded database, not the host (research R42).
        services.AddSingleton<ITimeZoneCatalog, NodaTimeZoneCatalog>();

        services.AddScoped<AuditTrailInterceptor>();
        services.AddScoped<SoftDeleteInterceptor>();
        services.AddScoped<TenantStampingInterceptor>();
        services.AddScoped<AuditVersionInterceptor>();
        services.AddDbContext<TicketingDbContext>((sp, options) =>
        {
            options.UseConfiguredProvider(sp.GetRequiredService<IOptions<DatabaseOptions>>().Value);

            // Order matters: the audit trail first, while a delete is still a delete, adds its records to the
            // same save; soft delete then turns a delete into an update; tenant and version/actor stamping
            // run last, so they stamp the new audit records too (research R29). The outbox interceptor is last of all: it needs the tenant already stamped on inserted entities and adds its rows in the same save (feature 012, research R113).
            options.AddInterceptors(
                sp.GetRequiredService<AuditTrailInterceptor>(),
                sp.GetRequiredService<SoftDeleteInterceptor>(),
                sp.GetRequiredService<TenantStampingInterceptor>(),
                sp.GetRequiredService<AuditVersionInterceptor>(),
                sp.GetRequiredService<OutboxInterceptor>());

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
        services.AddScoped<IEventRepository, EventRepository>();
        services.AddScoped<IVenueRepository, VenueRepository>();
        services.AddScoped<ITicketTypeRepository, TicketTypeRepository>();
        services.AddScoped<IOrganizerDirectory, OrganizerDirectory>();
        services.AddScoped<IAuditRecordReader, AuditRecordReader>();
        services.AddScoped<IOrderRepository, OrderRepository>();
        services.AddScoped<ICheckInRepository, CheckInRepository>();
        services.AddSingleton<ICheckInEvents, CheckInEvents>();
        services.AddScoped<IIdempotencyStore, EfIdempotencyStore>();
        services.AddSingleton<ITicketCodeGenerator, RandomTicketCodeGenerator>();
        services.AddSingleton<IApplicationStopping, HostApplicationStopping>();

        // The payment provider behind IPaymentGateway, with its resilience handler and readiness check (INT-03).
        services.AddPayments(configuration);
        services.AddScoped<DevDataSeeder>();

        // The optional read cache behind IReadCache: Redis or memory provider, guard, epoch and readiness check (INT-04).
        services.AddReadCache(configuration);

        services.AddHostedService<DatabaseInitializerHostedService>();

        // Background jobs: stores, tenant scopes and one hosted service per job, started after the initializer (INT-01).
        services.AddJobs();

        // Domain-event messaging: stores and the transport chosen by Messaging:Provider (INT-02).
        services.AddMessaging(configuration);

        // Database spans come from the provider, so they are registered here, not in the Api (DAT-02, R14).
        services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddNpgsql());

        // Readiness: can the database be reached? Provider-neutral EF Core check with a 5 s timeout (research R13).
        services.AddHealthChecks().AddDbContextCheck<TicketingDbContext>(DatabaseHealthCheckName, tags: [ReadyTag]);
        services.Configure<HealthCheckServiceOptions>(options =>
        {
            foreach (var registration in options.Registrations.Where(r => r.Name == DatabaseHealthCheckName))
            {
                registration.Timeout = TimeSpan.FromSeconds(5);
            }
        });

        return services;
    }
}
