using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Audit;
using Acme.Ticketing.Application.Events;
using Acme.Ticketing.Application.Identity;
using Acme.Ticketing.Application.Orders;
using Acme.Ticketing.Application.TicketTypes;
using Acme.Ticketing.Application.Venues;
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
        services.AddScoped<IEventService, EventService>();
        services.AddScoped<IVenueService, VenueService>();
        services.AddScoped<ITicketTypeService, TicketTypeService>();
        services.AddScoped<IAuditRecordService, AuditRecordService>();
        services.AddScoped<IOrderService, OrderService>();
        services.AddScoped<IOrderAdminService, OrderAdminService>();

        // Typed, validated order and idempotency settings; an invalid value stops startup naming the key (CB-04).
        services.AddOptions<OrdersOptions>().BindConfiguration(OrdersOptions.SectionName).ValidateOnStart();
        services.AddSingleton<IValidateOptions<OrdersOptions>, OrdersOptionsValidator>();
        services.AddOptions<IdempotencyOptions>().BindConfiguration(IdempotencyOptions.SectionName).ValidateOnStart();
        services.AddSingleton<IValidateOptions<IdempotencyOptions>, IdempotencyOptionsValidator>();
        return services;
    }
}
