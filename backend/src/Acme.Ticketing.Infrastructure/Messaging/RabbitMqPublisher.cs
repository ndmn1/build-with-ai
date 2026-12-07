using System.Diagnostics;
using System.Text;
using Acme.Ticketing.Application.Messaging;
using RabbitMQ.Client;

namespace Acme.Ticketing.Infrastructure.Messaging;

/// <summary>
/// Publishes an envelope to RabbitMQ and returns when the broker has confirmed it (INT-02). Persistent, with the AMQP properties and headers of
/// <c>contracts/events.md</c>. A normal event goes to <c>acme.events</c> with the type as routing key; a replay (a target consumer) goes to that
/// consumer's queue by name through the default exchange, as a mandatory message, so a missing queue is a refusal and not a silent loss.
/// Creating it connects to nothing: the connection opens on the first publish.
/// </summary>
public sealed class RabbitMqPublisher(RabbitMqConnection connection, RabbitMqTopology topology) : IMessagePublisher
{
    public async Task PublishAsync(MessageEnvelope envelope, string? targetConsumer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        var body = Encoding.UTF8.GetBytes(EnvelopeSerializer.Serialize(envelope));
        var properties = Properties(envelope, 1, targetConsumer);
        properties.Headers!["traceparent"] = Activity.Current?.Id ?? envelope.Traceparent;

        // The topology call and the publish share one deadline through the connection's own timeout handling.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            await topology.EnsureExchangesAsync(timeout.Token);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or MessagePublishException))
        {
            throw new MessagePublishException("connection", ex);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new MessagePublishException("timeout");
        }

        if (targetConsumer is null)
        {
            await connection.PublishAsync(RabbitMqTopology.EventsExchange, envelope.Type, false, properties, body, cancellationToken);
        }
        else
        {
            await connection.PublishAsync(string.Empty, RabbitMqTopology.QueueName(targetConsumer), true, properties, body, cancellationToken);
        }
    }

    internal static BasicProperties Properties(MessageEnvelope envelope, int attempt, string? targetConsumer)
    {
        var headers = new Dictionary<string, object?>
        {
            ["x-version"] = envelope.Version,
            ["x-tenant"] = envelope.TenantId.ToString(),
            ["x-attempt"] = attempt,
        };
        if (targetConsumer is not null)
        {
            headers["x-target-consumer"] = targetConsumer;
        }

        return new BasicProperties
        {
            ContentType = "application/json",
            ContentEncoding = "utf-8",
            DeliveryMode = DeliveryModes.Persistent,
            MessageId = envelope.MessageId.ToString(),
            CorrelationId = envelope.CorrelationId,
            Type = envelope.Type,
            Timestamp = new AmqpTimestamp(envelope.OccurredAt.ToUnixTimeSeconds()),
            Headers = headers,
        };
    }
}
