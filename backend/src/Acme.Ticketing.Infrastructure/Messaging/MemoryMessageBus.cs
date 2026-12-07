using System.Threading.Channels;
using Acme.Ticketing.Application.Messaging;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Acme.Ticketing.Infrastructure.Messaging;

/// <summary>
/// The in-process transport (<c>Messaging:Provider</c> = <c>Memory</c>, research R115): the same delivery, delay and target rules as the
/// RabbitMQ provider, correct for one copy of the service only. Deliveries wait in memory, so a stop (host shutdown or
/// <see cref="Dispose"/>) leaves unacknowledged ones to the outbox's at-least-once republishing on the next start, not to this class.
/// </summary>
public sealed class MemoryMessageBus : IMessagePublisher, IMessageSubscriber, IDisposable
{
    private readonly TimeProvider _clock;
    private readonly ILogger<MemoryMessageBus> _logger;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Subscription> _subscriptions = [];
    private readonly Lock _gate = new();
    private readonly CancellationTokenRegistration _lifetimeRegistration;
    private bool _logged;

    public MemoryMessageBus(TimeProvider clock, ILogger<MemoryMessageBus> logger, IHostApplicationLifetime? lifetime = null)
    {
        _clock = clock;
        _logger = logger;
        if (lifetime is not null)
        {
            _lifetimeRegistration = lifetime.ApplicationStopping.Register(Stop);
        }
    }

    /// <summary>Stops every consumer loop and pending redelivery. Deliveries not yet acknowledged are dropped.</summary>
    public void Stop()
    {
        if (!_stop.IsCancellationRequested)
        {
            _stop.Cancel();
        }
    }

    public Task PublishAsync(MessageEnvelope envelope, string? targetConsumer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        Subscription[] targets;
        lock (_gate)
        {
            // A replay is aimed at one consumer by name and ignores the type binding, as the default-exchange route does in RabbitMQ.
            targets = [.. _subscriptions.Where(s => targetConsumer is null
                ? s.Types.Contains(envelope.Type, StringComparer.Ordinal)
                : string.Equals(s.Consumer, targetConsumer, StringComparison.Ordinal))];
        }

        foreach (var target in targets)
        {
            target.Queue.Writer.TryWrite(new Delivery(envelope, 1));
        }

        return Task.CompletedTask;
    }

    public void Start(string consumer, IReadOnlyList<string> types, Func<MessageEnvelope, int, CancellationToken, Task<ConsumerResult>> handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(consumer);
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(handler);

        var subscription = new Subscription(consumer, [.. types], Channel.CreateUnbounded<Delivery>(new UnboundedChannelOptions { SingleReader = true }));
        lock (_gate)
        {
            _subscriptions.Add(subscription);
            if (!_logged)
            {
                _logged = true;
                MemoryBusLog.InMemoryTransport(_logger);
            }
        }

        _ = Task.Run(() => LoopAsync(subscription, handler), CancellationToken.None);
    }

    public void Dispose()
    {
        Stop();
        _lifetimeRegistration.Dispose();
        _stop.Dispose();
    }

    private async Task LoopAsync(Subscription subscription, Func<MessageEnvelope, int, CancellationToken, Task<ConsumerResult>> handler)
    {
        var token = _stop.Token;
        try
        {
            await foreach (var delivery in subscription.Queue.Reader.ReadAllAsync(token))
            {
                ConsumerResult result;
                try
                {
                    result = await handler(delivery.Envelope, delivery.Attempt, token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
#pragma warning disable CA1031 // A handler that throws is treated as a retry; the runner normally never throws.
                catch (Exception)
#pragma warning restore CA1031
                {
                    result = ConsumerResult.Retry(TimeSpan.FromSeconds(1));
                }

                if (result is ConsumerRetry retry)
                {
                    _ = RedeliverAsync(subscription, delivery with { Attempt = delivery.Attempt + 1 }, retry.Delay);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped: nothing more to deliver.
        }
    }

    private async Task RedeliverAsync(Subscription subscription, Delivery delivery, TimeSpan delay)
    {
        try
        {
            await Task.Delay(delay, _clock, _stop.Token);
            subscription.Queue.Writer.TryWrite(delivery);
        }
        catch (OperationCanceledException)
        {
            // Stopped before the delay passed: the delivery is left unacknowledged.
        }
    }

    private sealed record Delivery(MessageEnvelope Envelope, int Attempt);

    private sealed record Subscription(string Consumer, IReadOnlyList<string> Types, Channel<Delivery> Queue);
}

internal static partial class MemoryBusLog
{
    [LoggerMessage(EventId = 6001, Level = LogLevel.Information, Message = "Messaging transport is the in-process Memory provider: correct for one copy of the service only")]
    public static partial void InMemoryTransport(ILogger logger);
}
