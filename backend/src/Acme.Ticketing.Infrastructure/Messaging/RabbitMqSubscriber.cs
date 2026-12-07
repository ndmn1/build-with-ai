using System.Text;
using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Infrastructure.Caching;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Acme.Ticketing.Infrastructure.Messaging;

/// <summary>
/// Consumes the queue of a named consumer (INT-02, research R115). Manual acknowledgements after the runner's result, prefetch from
/// <c>Messaging:RabbitMq:Prefetch</c>, one delivery at a time per consumer. A retry result is republished (confirmed) to the nearest tier queue with
/// <c>x-attempt + 1</c> and then acknowledged; a dead result is acknowledged. On shutdown consuming stops and deliveries in flight stay unacknowledged,
/// so the broker redelivers them. <see cref="Start"/> returns at once; a broker that is down is retried in the background and never stops the service.
/// </summary>
public sealed class RabbitMqSubscriber : IMessageSubscriber, IAsyncDisposable
{
    private static readonly TimeSpan SetupRetry = TimeSpan.FromSeconds(2);

    private readonly RabbitMqConnection _connection;
    private readonly RabbitMqTopology _topology;
    private readonly IOptions<MessagingOptions> _options;
    private readonly ILogger<RabbitMqSubscriber> _logger;
    private readonly LogRateLimiter _limiter;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Task> _loops = [];
    private readonly List<IChannel> _channels = [];
    private readonly Lock _gate = new();
    private readonly CancellationTokenRegistration _lifetimeRegistration;

    public RabbitMqSubscriber(
        RabbitMqConnection connection,
        RabbitMqTopology topology,
        IOptions<MessagingOptions> options,
        ILogger<RabbitMqSubscriber> logger,
        TimeProvider? clock = null,
        IHostApplicationLifetime? lifetime = null)
    {
        _connection = connection;
        _topology = topology;
        _options = options;
        _logger = logger;
        _limiter = new LogRateLimiter(clock ?? TimeProvider.System);
        if (lifetime is not null)
        {
            _lifetimeRegistration = lifetime.ApplicationStopping.Register(() => _stop.Cancel());
        }
    }

    public void Start(string consumer, IReadOnlyList<string> types, Func<MessageEnvelope, int, CancellationToken, Task<ConsumerResult>> handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(consumer);
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(handler);
        var loop = Task.Run(() => SetUpAsync(consumer, [.. types], handler), CancellationToken.None);
        lock (_gate)
        {
            _loops.Add(loop);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _lifetimeRegistration.Dispose();
        Task[] loops;
        IChannel[] channels;
        lock (_gate)
        {
            loops = [.. _loops];
            channels = [.. _channels];
        }

        await Task.WhenAll(loops.Select(l => l.ContinueWith(_ => { }, TaskScheduler.Default)));
        foreach (var channel in channels)
        {
            try
            {
                await channel.DisposeAsync();
            }
#pragma warning disable CA1031 // Shutdown must not throw.
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }

        _stop.Dispose();
    }

    // Retries the whole setup until it works once; after that the client recovers channel and consumer by itself.
    private async Task SetUpAsync(string consumer, IReadOnlyList<string> types, Func<MessageEnvelope, int, CancellationToken, Task<ConsumerResult>> handler)
    {
        var token = _stop.Token;
        while (!token.IsCancellationRequested)
        {
            try
            {
                await _topology.DeclareConsumerAsync(consumer, types, token);
                var channel = await _connection.CreateChannelAsync(token);
                lock (_gate)
                {
                    _channels.Add(channel);
                }

                await channel.BasicQosAsync(0, (ushort)_options.Value.RabbitMq.Prefetch, false, token);
                var queue = RabbitMqTopology.QueueName(consumer);
                var amqp = new AsyncEventingBasicConsumer(channel);
                amqp.ReceivedAsync += (_, delivery) => OnDeliveryAsync(consumer, channel, delivery, handler, token);
                await channel.BasicConsumeAsync(queue, autoAck: false, amqp, token);
                RabbitMqLog.Consuming(_logger, consumer, queue);
                return;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // Any setup failure is retried; the service must keep running.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                if (_limiter.TryPass("subscribe:" + consumer, out var suppressed))
                {
                    RabbitMqLog.SubscribeFailed(_logger, consumer, ex.GetType().Name, suppressed);
                }
            }

            try
            {
                await Task.Delay(SetupRetry, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task OnDeliveryAsync(
        string consumer,
        IChannel channel,
        BasicDeliverEventArgs delivery,
        Func<MessageEnvelope, int, CancellationToken, Task<ConsumerResult>> handler,
        CancellationToken token)
    {
        if (token.IsCancellationRequested)
        {
            return; // Left unacknowledged: the broker redelivers it after the stop.
        }

        var properties = delivery.BasicProperties;
        var envelope = EnvelopeSerializer.Read(delivery.Body.Span) with { Traceparent = Header(properties, "traceparent") };
        var attempt = int.TryParse(Header(properties, "x-attempt"), out var parsed) && parsed > 0 ? parsed : 1;

        ConsumerResult result;
        try
        {
            result = await handler(envelope, attempt, token);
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

        try
        {
            if (result is ConsumerRetry retry)
            {
                await RepublishToTierAsync(consumer, delivery, envelope, attempt + 1, retry.Delay, token);
            }

            await channel.BasicAckAsync(delivery.DeliveryTag, false, CancellationToken.None);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Stopped before the answer: unacknowledged, redelivered later.
        }
#pragma warning disable CA1031 // A failed answer leaves the delivery unacknowledged; the broker redelivers and the runner is idempotent.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            RabbitMqLog.AnswerFailed(_logger, consumer, envelope.MessageId, ex.GetType().Name);
        }
    }

    private async Task RepublishToTierAsync(string consumer, BasicDeliverEventArgs delivery, MessageEnvelope envelope, int nextAttempt, TimeSpan delay, CancellationToken token)
    {
        var source = delivery.BasicProperties;
        var headers = new Dictionary<string, object?>
        {
            ["x-version"] = envelope.Version,
            ["x-tenant"] = envelope.TenantId.ToString(),
            ["x-attempt"] = nextAttempt,
        };
        var traceparent = Header(source, "traceparent");
        if (traceparent is not null)
        {
            headers["traceparent"] = traceparent;
        }

        var properties = new BasicProperties
        {
            ContentType = source.ContentType,
            ContentEncoding = source.ContentEncoding,
            DeliveryMode = DeliveryModes.Persistent,
            MessageId = source.MessageId,
            CorrelationId = source.CorrelationId,
            Type = source.Type,
            Timestamp = source.Timestamp,
            Headers = headers,
        };
        var tier = RabbitMqTopology.TierQueueName(consumer, _topology.TierFor(delay));
        await _connection.PublishAsync(string.Empty, tier, true, properties, delivery.Body, token);
    }

    private static string? Header(IReadOnlyBasicProperties properties, string name) =>
        properties.Headers is not null && properties.Headers.TryGetValue(name, out var value)
            ? value switch
            {
                byte[] bytes => Encoding.UTF8.GetString(bytes),
                null => null,
                _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture),
            }
            : null;
}
