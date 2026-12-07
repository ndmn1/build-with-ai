using Acme.Ticketing.Application.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace Acme.Ticketing.Infrastructure.Messaging;

/// <summary>
/// The RabbitMQ objects of <c>contracts/events.md</c>, declared idempotently by publisher and subscriber: exchanges <c>acme.events</c> (topic) and
/// <c>acme.retry</c> (direct), per consumer a quorum queue bound by event type, and tier queues <c>acme.q.&lt;consumer&gt;.retry.&lt;n&gt;s</c> for the doubling retry
/// delays up to <c>RetryMaxSeconds</c>. A declaration that fails because the object exists with other arguments is logged as an error and skipped:
/// the service keeps running and the outbox keeps the events.
/// </summary>
public sealed class RabbitMqTopology(RabbitMqConnection connection, IOptions<MessagingOptions> options, ILogger<RabbitMqTopology> logger) : IDisposable
{
    public const string EventsExchange = "acme.events";
    public const string RetryExchange = "acme.retry";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _exchangesDeclared;

    public void Dispose() => _gate.Dispose();

    public static string QueueName(string consumer) => $"acme.q.{consumer}";

    public static string TierQueueName(string consumer, int seconds) => $"acme.q.{consumer}.retry.{seconds}s";

    /// <summary>The tier delays in seconds: <c>RetryBaseSeconds</c> doubled up to <c>RetryMaxSeconds</c>, which is the last tier.</summary>
    public IReadOnlyList<int> TierSeconds()
    {
        var consumers = options.Value.Consumers;
        var max = Math.Max(1, consumers.RetryMaxSeconds);
        var tiers = new List<int>();
        for (long seconds = Math.Max(1, consumers.RetryBaseSeconds); seconds < max; seconds *= 2)
        {
            tiers.Add((int)seconds);
        }

        tiers.Add(max);
        return tiers;
    }

    /// <summary>The nearest tier at or above <paramref name="delay"/>; the last tier for a longer delay.</summary>
    public int TierFor(TimeSpan delay)
    {
        var tiers = TierSeconds();
        foreach (var tier in tiers)
        {
            if (tier >= delay.TotalSeconds)
            {
                return tier;
            }
        }

        return tiers[^1];
    }

    /// <summary>Declares the two exchanges once. Failures are logged and retried at the next call.</summary>
    public async Task EnsureExchangesAsync(CancellationToken cancellationToken)
    {
        if (_exchangesDeclared)
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_exchangesDeclared)
            {
                return;
            }

            await using var channel = await connection.CreateChannelAsync(cancellationToken);
            await channel.ExchangeDeclareAsync(EventsExchange, ExchangeType.Topic, durable: true, autoDelete: false, cancellationToken: cancellationToken);
            await channel.ExchangeDeclareAsync(RetryExchange, ExchangeType.Direct, durable: true, autoDelete: false, cancellationToken: cancellationToken);
            _exchangesDeclared = true;
        }
        catch (Exception ex) when (ex is OperationInterruptedException or AlreadyClosedException)
        {
            RabbitMqLog.DeclareFailed(logger, "exchanges", ex.GetType().Name);
            throw new MessagePublishException("refused", ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Declares the consumer's queue, its bindings and its tier queues. A mismatched queue is logged and left as it is. Connection errors propagate
    /// so the caller can try again.
    /// </summary>
    public async Task DeclareConsumerAsync(string consumer, IReadOnlyList<string> types, CancellationToken cancellationToken)
    {
        await EnsureExchangesAsync(cancellationToken);
        var queue = QueueName(consumer);
        await DeclareAsync(queue, Quorum(), cancellationToken);
        await BindAsync(queue, RetryExchange, consumer, cancellationToken);
        foreach (var type in types)
        {
            await BindAsync(queue, EventsExchange, type, cancellationToken);
        }

        foreach (var seconds in TierSeconds())
        {
            var arguments = Quorum();
            arguments["x-message-ttl"] = seconds * 1000L;
            arguments["x-dead-letter-exchange"] = RetryExchange;
            arguments["x-dead-letter-routing-key"] = consumer;
            await DeclareAsync(TierQueueName(consumer, seconds), arguments, cancellationToken);
        }
    }

    private static Dictionary<string, object?> Quorum() => new() { ["x-queue-type"] = "quorum" };

    // One channel per declaration: a failed declaration closes its channel.
    private async Task DeclareAsync(string queue, Dictionary<string, object?> arguments, CancellationToken cancellationToken)
    {
        try
        {
            await using var channel = await connection.CreateChannelAsync(cancellationToken);
            await channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false, arguments, cancellationToken: cancellationToken);
        }
        catch (OperationInterruptedException ex) when (ex.ShutdownReason?.ReplyCode == 406)
        {
            RabbitMqLog.QueueMismatch(logger, queue);
        }
        catch (OperationInterruptedException ex)
        {
            RabbitMqLog.DeclareFailed(logger, queue, ex.GetType().Name);
        }
    }

    private async Task BindAsync(string queue, string exchange, string routingKey, CancellationToken cancellationToken)
    {
        try
        {
            await using var channel = await connection.CreateChannelAsync(cancellationToken);
            await channel.QueueBindAsync(queue, exchange, routingKey, cancellationToken: cancellationToken);
        }
        catch (OperationInterruptedException ex)
        {
            RabbitMqLog.DeclareFailed(logger, queue, ex.GetType().Name);
        }
    }
}
