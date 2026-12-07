using Acme.Ticketing.Application.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Infrastructure.Messaging;

/// <summary>
/// Starts the subscription of every registered <see cref="IDomainEventConsumer"/> through <see cref="IMessageSubscriber"/>, with
/// <see cref="ConsumerRunner.Handler"/> as the handler, after the database initializer (hosted services start in registration order) and only
/// while <c>Messaging:Enabled</c> and <c>Messaging:WorkersEnabled</c> (INT-01). Registered before the relay, so a consumer is listening before
/// the first event is published. The runner does no logging; the outcome of each delivery is logged here, with the envelope's correlation ID in
/// scope (OBS-02). The transport stops its own loops when the host stops.
/// </summary>
public sealed class ConsumerHostedService(
    IServiceScopeFactory scopes,
    IServiceProvider services,
    ConsumerRunner runner,
    IOptions<MessagingOptions> options,
    ILogger<ConsumerHostedService> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (!settings.Enabled || !settings.WorkersEnabled)
        {
            return Task.CompletedTask;
        }

        var subscriber = services.GetRequiredService<IMessageSubscriber>();
        using var scope = scopes.CreateScope();
        var started = new HashSet<string>(StringComparer.Ordinal);
        foreach (var consumer in scope.ServiceProvider.GetServices<IDomainEventConsumer>())
        {
            if (consumer is IToggledConsumer { IsEnabled: false })
            {
                continue;
            }

            var name = consumer.Name;
            if (!started.Add(name))
            {
                MessagingLog.ConsumerDuplicate(logger, name);
                continue;
            }

            var types = consumer.Types.ToList();
            subscriber.Start(name, types, Logged(name, runner.Handler(name)));
            MessagingLog.ConsumerStarted(logger, name, types.Count);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private Func<MessageEnvelope, int, CancellationToken, Task<ConsumerResult>> Logged(
        string consumer, Func<MessageEnvelope, int, CancellationToken, Task<ConsumerResult>> inner) =>
        async (envelope, attempt, cancellationToken) =>
        {
            using var logScope = logger.BeginScope(new Dictionary<string, object?> { ["CorrelationId"] = envelope.CorrelationId ?? envelope.MessageId.ToString() });
            var result = await inner(envelope, attempt, cancellationToken);
            switch (result)
            {
                case ConsumerRetry retry:
                    MessagingLog.ConsumerRetry(logger, consumer, envelope.MessageId, attempt, retry.Delay);
                    break;
                case ConsumerDead dead:
                    MessagingLog.ConsumerDead(logger, consumer, envelope.MessageId, dead.Reason);
                    break;
                default:
                    MessagingLog.ConsumerAck(logger, consumer, envelope.MessageId);
                    break;
            }

            return result;
        };
}
