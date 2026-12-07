using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Audit;
using Acme.Ticketing.Application.Caching;
using Acme.Ticketing.Application.CheckIns;
using Acme.Ticketing.Application.Events;
using Acme.Ticketing.Application.Identity;
using Acme.Ticketing.Application.Jobs;
using Acme.Ticketing.Application.Live;
using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Application.Notifications;
using Acme.Ticketing.Application.Orders;
using Acme.Ticketing.Application.TicketTypes;
using Acme.Ticketing.Application.Venues;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Application;

/// <summary>The Application layer's single composition root (CB-03).</summary>
public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);

        // Who and for which organizer: scoped holders set once per request by the API (research R26).
        services.AddScoped<CurrentUser>();
        services.AddScoped<ICurrentUser>(sp => sp.GetRequiredService<CurrentUser>());
        services.AddScoped<TenantContext>();
        services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContext>());
        AddCatalogServices(services);
        services.AddScoped<IAuditRecordService, AuditRecordService>();
        services.AddScoped<IOrderSettlement, OrderSettlement>();
        services.AddScoped<IOrderService, OrderService>();
        services.AddScoped<IOrderAdminService, OrderAdminService>();

        // Typed, validated order and idempotency settings; an invalid value stops startup naming the key (CB-04).
        services.AddOptions<OrdersOptions>().BindConfiguration(OrdersOptions.SectionName).ValidateOnStart();
        services.AddSingleton<IValidateOptions<OrdersOptions>, OrdersOptionsValidator>();
        services.AddOptions<IdempotencyOptions>().BindConfiguration(IdempotencyOptions.SectionName).ValidateOnStart();
        services.AddSingleton<IValidateOptions<IdempotencyOptions>, IdempotencyOptionsValidator>();

        // Check-in (feature 006): the write and read services, the typed settings and the counter by result.
        services.AddScoped<ICheckInService, CheckInService>();
        services.AddScoped<ICheckInQueryService, CheckInQueryService>();
        services.AddOptions<CheckInOptions>().BindConfiguration(CheckInOptions.SectionName).ValidateOnStart();
        services.AddSingleton<IValidateOptions<CheckInOptions>, CheckInOptionsValidator>();
        services.AddSingleton<CheckInTelemetry>();

        // Background jobs (feature 005): typed, validated settings and the jobs themselves. The hosted services that
        // schedule them live in Infrastructure (research R68).
        services.AddOptions<JobsOptions>().BindConfiguration(JobsOptions.SectionName).ValidateOnStart();
        services.AddSingleton<IValidateOptions<JobsOptions>, JobsOptionsValidator>();
        services.AddSingleton<JobTelemetry>();
        services.AddScoped<ExpireOrdersJob>();
        services.AddScoped<SettlePaymentsJob>();
        services.AddScoped<PurgeIdempotencyJob>();
        services.AddScoped<MessagingPurgeJob>();
        AddMessagingOptions(services);

        // The notification endpoints (feature 012 US4) work on the settings tables, so their services exist whatever the switches are.
        services.AddScoped<INotificationSettingsService, NotificationSettingsService>();
        services.AddScoped<IAlertPreferenceService, AlertPreferenceService>();
        services.AddScoped<INotificationMessageService, NotificationMessageService>();
        return services;
    }

    /// <summary>
    /// Typed settings and meters of feature 012 (domain events, notifications, live updates). Each section is validated at start,
    /// naming the key and never a value; while a section's <c>Enabled</c> is false nothing else in it is checked (CB-04, FR-1230).
    /// </summary>
    private static void AddMessagingOptions(IServiceCollection services)
    {
        services.AddOptions<MessagingOptions>().BindConfiguration(MessagingOptions.SectionName).ValidateOnStart();
        services.AddSingleton<IValidateOptions<MessagingOptions>>(sp => new MessagingOptionsValidator(sp.GetService<IConfiguration>()));
        services.AddSingleton<IValidateOptions<MessagingOptions>, CrossSectionOptionsValidator>();
        services.AddOptions<NotificationOptions>().BindConfiguration(NotificationOptions.SectionName).ValidateOnStart();
        services.AddSingleton<IValidateOptions<NotificationOptions>>(sp => new NotificationOptionsValidator(
            sp.GetService<IConfiguration>(),
            sp.GetService<IRuntimeEnvironment>()?.AllowsLocalCredentials ?? false));
        services.AddOptions<LiveOptions>().BindConfiguration(LiveOptions.SectionName).ValidateOnStart();
        services.AddSingleton<IValidateOptions<LiveOptions>>(sp => new LiveOptionsValidator(sp.GetService<IConfiguration>()));
        services.AddSingleton<MessagingTelemetry>();
        services.AddSingleton<ConsumerRunner>();
        services.AddScoped<DeadEventService>();
        services.AddSingleton<NotificationTelemetry>();
        services.AddSingleton<LiveTelemetry>();
    }

    /// <summary>
    /// The three catalog services and the optional read cache (feature 011). The concrete services are registered as themselves; when
    /// <c>Cache:Enabled</c> is true each interface resolves to its caching decorator, otherwise to the concrete service, so "off" is
    /// exactly the code that ran before (research R97, FR-1114). The cache port itself is registered by Infrastructure.
    /// </summary>
    private static void AddCatalogServices(IServiceCollection services)
    {
        services.AddOptions<CacheOptions>().BindConfiguration(CacheOptions.SectionName).ValidateOnStart();
        services.AddSingleton<IValidateOptions<CacheOptions>, CacheOptionsValidator>();
        services.AddSingleton<CacheTelemetry>();
        services.AddSingleton<SingleFlight>();
        services.AddScoped<CachedReader>();
        services.AddScoped<CacheInvalidator>();

        services.AddScoped<EventService>();
        services.AddScoped<VenueService>();
        services.AddScoped<TicketTypeService>();
        services.AddScoped<IEventService>(sp => CacheEnabled(sp)
            ? new CachedEventService(sp.GetRequiredService<EventService>(), sp.GetRequiredService<ITenantContext>(), sp.GetRequiredService<CachedReader>(), sp.GetRequiredService<CacheInvalidator>())
            : sp.GetRequiredService<EventService>());
        services.AddScoped<IVenueService>(sp => CacheEnabled(sp)
            ? new CachedVenueService(sp.GetRequiredService<VenueService>(), sp.GetRequiredService<ITenantContext>(), sp.GetRequiredService<CachedReader>(), sp.GetRequiredService<CacheInvalidator>())
            : sp.GetRequiredService<VenueService>());
        services.AddScoped<ITicketTypeService>(sp => CacheEnabled(sp)
            ? new CachedTicketTypeService(
                sp.GetRequiredService<TicketTypeService>(),
                sp.GetRequiredService<ITenantContext>(),
                sp.GetRequiredService<CachedReader>(),
                sp.GetRequiredService<CacheInvalidator>(),
                sp.GetRequiredService<IOrderRepository>(),
                sp.GetRequiredService<TimeProvider>())
            : sp.GetRequiredService<TicketTypeService>());
    }

    private static bool CacheEnabled(IServiceProvider services) => services.GetRequiredService<IOptions<CacheOptions>>().Value.Enabled;

    /// <summary>
    /// The notification consumer, planning helpers, template renderer, channel registry and dispatcher (feature 012, US2). Registered
    /// always, like the read cache: a host that adds its settings late would otherwise miss them. While <c>Notifications:Enabled</c> is
    /// false the consumer reports itself off (<see cref="IToggledConsumer"/>) so nothing subscribes for it, and the dispatcher is never
    /// resolved (FR-1231). Called from Infrastructure's <c>AddNotifications</c>, which owns the ports (stores, readers, senders, breaker,
    /// template source).
    /// </summary>
    public static IServiceCollection AddNotificationsApplication(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<TemplateCatalog>();
        services.TryAddSingleton<TemplateRenderer>();
        services.TryAddSingleton<ChannelRegistry>();
        services.TryAddSingleton<NotificationDispatcher>();
        services.TryAddScoped<SoldOutTracker>();
        services.TryAddScoped<DailyCapGate>();
        services.AddScoped<IDomainEventConsumer, NotificationConsumer>();
        return services;
    }

    /// <summary>
    /// The live-update consumer, the coalescer and the sending state (feature 012, US3). Registered always, like the notification consumer,
    /// because a host may add its settings late: while <c>Live:Enabled</c> is false the consumer reports itself off (<see cref="IToggledConsumer"/>)
    /// and nothing subscribes for it (FR-1231). Called from Infrastructure's <c>AddLive</c>, which owns <see cref="ILiveFigures"/>.
    /// </summary>
    public static IServiceCollection AddLiveApplication(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<LiveState>();
        services.TryAddSingleton<LiveCoalescer>();
        services.AddScoped<IDomainEventConsumer, LiveUpdateConsumer>();
        return services;
    }
}
