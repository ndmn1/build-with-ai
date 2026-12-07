using Acme.Ticketing.Application;
using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Notifications;
using Acme.Ticketing.Domain.Notifications;
using Acme.Ticketing.Infrastructure.TimeZones;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Infrastructure.Notifications;

/// <summary>The in-memory senders of the <c>Recording</c> providers, one per channel, so a test or a developer can read what was "sent".</summary>
public sealed class RecordingSenders
{
    public RecordingSender Email { get; } = new(ChannelRules.Email);

    public RecordingSender Sms { get; } = new(ChannelRules.Sms);
}

/// <summary>
/// Registers notifications (feature 012, INT-06, CB-03), called from <c>AddMessaging</c>. Like messaging, nothing here reads a setting while
/// the service graph is built, so a host that adds its settings late still gets what it asked for: the stores, readers, senders (the
/// provider of each channel is chosen when the sender is first needed), the breaker, the dispatch service and the readiness check are
/// always registered, and each decides at run time from the validated <see cref="NotificationOptions"/>. While
/// <c>Notifications:Enabled</c> is false the consumer is not subscribed, the dispatch service returns at once and no readiness entry is added.
/// </summary>
public static class NotificationsServiceCollectionExtensions
{
    public static IServiceCollection AddNotifications(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddNotificationsApplication();

        services.AddScoped<INotificationStore, EfNotificationStore>();
        services.AddScoped<EfNotificationSettingsRepository>();
        services.AddScoped<INotificationSettingsReader>(sp => sp.GetRequiredService<EfNotificationSettingsRepository>());
        services.AddScoped<INotificationSettingsRepository>(sp => sp.GetRequiredService<EfNotificationSettingsRepository>());
        services.AddScoped<EfAlertPreferenceRepository>();
        services.AddScoped<IAlertPreferenceReader>(sp => sp.GetRequiredService<EfAlertPreferenceRepository>());
        services.AddScoped<IAlertPreferenceRepository>(sp => sp.GetRequiredService<EfAlertPreferenceRepository>());
        services.AddScoped<IAttendeeContactReader, AttendeeContactReader>();
        services.AddScoped<INotificationContentReader, NotificationContentReader>();
        services.AddScoped<ITicketAvailabilityReader, TicketAvailabilityReader>();
        services.TryAddSingleton<ITemplateSource, FileTemplateSource>();
        services.TryAddSingleton<NodaTimeZoneCatalog>();
        services.TryAddSingleton<ITimeZoneConverter>(sp => sp.GetRequiredService<NodaTimeZoneCatalog>());

        // Senders: one per channel, the provider chosen by Notifications:<Channel>:Provider when the sender is first resolved.
        services.AddSingleton<RecordingSenders>();
        services.AddSingleton<SmtpEmailSender>();
        services.AddSingleton<ISnsClient, AwsSnsClient>();
        services.AddSingleton<SnsSmsSender>();
        services.AddSingleton<INotificationSender>(sp =>
            string.Equals(sp.GetRequiredService<IOptions<NotificationOptions>>().Value.Email.Provider, NotificationOptions.RecordingProvider, StringComparison.OrdinalIgnoreCase)
                ? sp.GetRequiredService<RecordingSenders>().Email
                : sp.GetRequiredService<SmtpEmailSender>());
        services.AddSingleton<INotificationSender>(sp =>
            string.Equals(sp.GetRequiredService<IOptions<NotificationOptions>>().Value.Sms.Provider, NotificationOptions.SnsProvider, StringComparison.OrdinalIgnoreCase)
                ? sp.GetRequiredService<SnsSmsSender>()
                : sp.GetRequiredService<RecordingSenders>().Sms);

        services.AddSingleton<ChannelBreaker>();
        services.AddSingleton<IChannelBreaker>(sp => sp.GetRequiredService<ChannelBreaker>());

        // After the relay and the consumer host: a message is planned before it can be dispatched.
        services.AddHostedService<NotificationDispatchService>();

        services.AddSingleton<NotificationsHealthCheck>();
        services.AddOptions<HealthCheckServiceOptions>().Configure<IOptions<NotificationOptions>>((health, notifications) =>
        {
            if (notifications.Value.Enabled)
            {
                health.Registrations.Add(new HealthCheckRegistration(
                    NotificationsHealthCheck.Name,
                    sp => sp.GetRequiredService<NotificationsHealthCheck>(),
                    failureStatus: null,
                    tags: [DependencyInjection.ReadyTag]));
            }
        });
        return services;
    }
}
