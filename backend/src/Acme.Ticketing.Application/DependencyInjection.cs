using Acme.Ticketing.Application.Events;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Acme.Ticketing.Application;

/// <summary>The Application layer's single composition root (CB-03).</summary>
public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<IEventService, EventService>();
        return services;
    }
}
