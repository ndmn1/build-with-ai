using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Infrastructure.Live;
using Acme.Ticketing.Infrastructure.Notifications;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Infrastructure.Messaging;

/// <summary>
/// Registers event messaging (feature 012, INT-02, CB-03). Like the read cache, nothing here reads a setting while the service graph is built,
/// so a host that adds its settings late (a test host, a settings provider) still gets what it asked for: the stores, the save interceptor, the
/// transports as lazily created singletons, the relay, the consumer host and the readiness check are registered always, and each decides at run
/// time from the validated <see cref="MessagingOptions"/>. While <c>Messaging:Enabled</c> is false the interceptor only forgets pending events,
/// both hosted services return at once without resolving a transport, and no readiness entry is added.
/// </summary>
public static class MessagingServiceCollectionExtensions
{
    public static IServiceCollection AddMessaging(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        // Stores are plain scoped services (also used by the operations tool without a host).
        services.AddScoped<IConsumedMessages, EfConsumedMessages>();
        services.AddScoped<IDeadEventStore, EfDeadEventStore>();
        services.AddScoped<IConsumerTransaction, EfConsumerTransaction>();
        services.AddScoped<EfOutboxStore>();
        services.AddScoped<IOutboxStore>(sp => sp.GetRequiredService<EfOutboxStore>());
        services.AddScoped<IOutboxRelayStore>(sp => sp.GetRequiredService<EfOutboxStore>());
        services.AddScoped<OutboxInterceptor>();

        // Transport: created only when something asks for it, i.e. when messaging is on.
        services.AddSingleton<MemoryMessageBus>();
        services.AddSingleton<IMessagePublisher>(sp => CreatePublisher(sp));
        services.AddSingleton<IMessageSubscriber>(sp => CreateSubscriber(sp));
        services.AddSingleton<MessagingState>();
        services.AddSingleton<RabbitMqConnection>();
        services.AddSingleton<RabbitMqTopology>();

        // Order matters: consumers listen before the relay publishes (the Memory bus drops events nobody listens for).
        services.AddHostedService<ConsumerHostedService>();
        services.AddHostedService<OutboxRelayService>();

        services.AddSingleton<MessagingHealthCheck>();
        services.AddOptions<HealthCheckServiceOptions>().Configure<IOptions<MessagingOptions>>((health, messaging) =>
        {
            if (messaging.Value.Enabled)
            {
                health.Registrations.Add(new HealthCheckRegistration(
                    MessagingHealthCheck.Name,
                    sp => sp.GetRequiredService<MessagingHealthCheck>(),
                    failureStatus: null,
                    tags: [DependencyInjection.ReadyTag]));
            }
        });
        // Notifications ride on the events: their consumer, dispatcher, senders and readiness check (INT-06).
        services.AddNotifications(configuration);
        // Live updates ride on the events too: their consumer, figures, probe and readiness check (INT-07).
        services.AddLive(configuration);
        return services;
    }

    private static IMessagePublisher CreatePublisher(IServiceProvider services) =>
        services.GetRequiredService<IOptions<MessagingOptions>>().Value.IsRabbitMq
            ? CreateRabbitMqPublisher(services)
            : services.GetRequiredService<MemoryMessageBus>();

    private static IMessageSubscriber CreateSubscriber(IServiceProvider services) =>
        services.GetRequiredService<IOptions<MessagingOptions>>().Value.IsRabbitMq
            ? CreateRabbitMqSubscriber(services)
            : services.GetRequiredService<MemoryMessageBus>();

    private static RabbitMqPublisher CreateRabbitMqPublisher(IServiceProvider services) =>
        new(services.GetRequiredService<RabbitMqConnection>(), services.GetRequiredService<RabbitMqTopology>());

    private static RabbitMqSubscriber CreateRabbitMqSubscriber(IServiceProvider services) =>
        new(
            services.GetRequiredService<RabbitMqConnection>(),
            services.GetRequiredService<RabbitMqTopology>(),
            services.GetRequiredService<IOptions<MessagingOptions>>(),
            services.GetRequiredService<ILogger<RabbitMqSubscriber>>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetService<IHostApplicationLifetime>());
}
