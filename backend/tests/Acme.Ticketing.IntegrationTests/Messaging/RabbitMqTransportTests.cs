using System.Collections.Concurrent;
using System.Diagnostics;
using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Domain.DomainEvents;
using Acme.Ticketing.Infrastructure.Messaging;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace Acme.Ticketing.IntegrationTests.Messaging;

/// <summary>
/// INT-02 and research R115 against the real broker (RabbitMQ container): the topology of contracts/events.md is declared idempotently, publishing is
/// confirmed and persistent, a retry result lands in the nearest tier and comes back with the next attempt number, a dead result is acknowledged, a
/// queue that exists with other arguments is logged as an error without stopping anything, and a cut connection recovers without losing a recorded event.
/// </summary>
public sealed class RabbitMqTransportTests : IAsyncLifetime
{
    private readonly List<IAsyncDisposable> _disposables = [];
    private readonly CapturingLoggerProvider _logs = new();
    private string _connectionString = string.Empty;

    public async ValueTask InitializeAsync() => _connectionString = await PostgresFixture.Current.EnsureRabbitMqAsync();

    public async ValueTask DisposeAsync()
    {
        foreach (var disposable in Enumerable.Reverse(_disposables))
        {
            await disposable.DisposeAsync();
        }

        GC.SuppressFinalize(this);
    }

    private static string NewConsumer() => "t" + Guid.NewGuid().ToString("N")[..10];

    private static MessageEnvelope Envelope(string type = "order.paid") =>
        new(Guid.CreateVersion7(), "corr-1", type, 1, DateTimeOffset.UtcNow, Guid.NewGuid(), new OrderEventData(Guid.NewGuid(), Guid.NewGuid(), [new TicketTypeQuantity(Guid.NewGuid(), 2)]));

    private Transport Create(string? connectionString = null, int baseSeconds = 1, int maxSeconds = 4, int publishTimeoutMs = 2000)
    {
        var options = Options.Create(new MessagingOptions
        {
            Enabled = true,
            RabbitMq = { ConnectionString = connectionString ?? _connectionString, PublishTimeoutMilliseconds = publishTimeoutMs, Prefetch = 4 },
            Consumers = { RetryBaseSeconds = baseSeconds, RetryMaxSeconds = maxSeconds },
        });
        var factory = LoggerFactory.Create(b => b.AddProvider(_logs));
        var state = new MessagingState(options, TimeProvider.System);
        var connection = new RabbitMqConnection(options, state, factory.CreateLogger<RabbitMqConnection>());
        var topology = new RabbitMqTopology(connection, options, factory.CreateLogger<RabbitMqTopology>());
        var publisher = new RabbitMqPublisher(connection, topology);
        var subscriber = new RabbitMqSubscriber(connection, topology, options, factory.CreateLogger<RabbitMqSubscriber>());
        var transport = new Transport(state, connection, topology, publisher, subscriber);
        _disposables.Add(subscriber);
        _disposables.Add(connection);
        return transport;
    }

    private sealed record Transport(MessagingState State, RabbitMqConnection Connection, RabbitMqTopology Topology, RabbitMqPublisher Publisher, RabbitMqSubscriber Subscriber);

    private static Func<MessageEnvelope, int, CancellationToken, Task<ConsumerResult>> Handler(ConcurrentQueue<(Guid Id, int Attempt, DateTimeOffset At)> into, Func<int, ConsumerResult>? result = null) =>
        (envelope, attempt, _) =>
        {
            into.Enqueue((envelope.MessageId, attempt, DateTimeOffset.UtcNow));
            return Task.FromResult(result?.Invoke(attempt) ?? ConsumerResult.Ack);
        };

    private static Task WaitForAsync(Func<bool> condition, string what, TimeSpan? timeout = null) =>
        MessagingTestHelpers.WaitUntilAsync(() => Task.FromResult(condition()), what, timeout ?? TimeSpan.FromSeconds(20));

    private static async Task<uint> MessageCountAsync(Transport transport, string queue)
    {
        await using var channel = await transport.Connection.CreateChannelAsync(CancellationToken.None);
        return (await channel.QueueDeclarePassiveAsync(queue)).MessageCount;
    }

    [Fact]
    public void Tiers_double_from_the_base_and_end_at_the_maximum_and_a_delay_maps_to_the_nearest_tier_above()
    {
        var topology = Create(baseSeconds: 10, maxSeconds: 600).Topology;

        topology.TierSeconds().ShouldBe([10, 20, 40, 80, 160, 320, 600]);
        topology.TierFor(TimeSpan.FromSeconds(10)).ShouldBe(10);
        topology.TierFor(TimeSpan.FromSeconds(11)).ShouldBe(20);
        topology.TierFor(TimeSpan.FromSeconds(320)).ShouldBe(320);
        topology.TierFor(TimeSpan.FromSeconds(5000)).ShouldBe(600);
        Create(baseSeconds: 5, maxSeconds: 5).Topology.TierSeconds().ShouldBe([5]);
    }

    [Fact]
    public async Task The_topology_is_declared_idempotently_by_two_transports()
    {
        var consumer = NewConsumer();
        var first = Create();
        var second = Create();

        await first.Topology.DeclareConsumerAsync(consumer, ["order.paid", "order.refunded"], TestContext.Current.CancellationToken);
        await second.Topology.DeclareConsumerAsync(consumer, ["order.paid", "order.refunded"], TestContext.Current.CancellationToken);
        await first.Topology.DeclareConsumerAsync(consumer, ["order.paid", "order.refunded"], TestContext.Current.CancellationToken);

        await using var channel = await first.Connection.CreateChannelAsync(TestContext.Current.CancellationToken);
        await channel.ExchangeDeclarePassiveAsync(RabbitMqTopology.EventsExchange, TestContext.Current.CancellationToken);
        await channel.ExchangeDeclarePassiveAsync(RabbitMqTopology.RetryExchange, TestContext.Current.CancellationToken);
        await channel.QueueDeclarePassiveAsync(RabbitMqTopology.QueueName(consumer), TestContext.Current.CancellationToken);
        foreach (var tier in first.Topology.TierSeconds())
        {
            await channel.QueueDeclarePassiveAsync(RabbitMqTopology.TierQueueName(consumer, tier), TestContext.Current.CancellationToken);
        }

        _logs.Entries.Where(e => e.Level >= LogLevel.Warning).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_publish_is_confirmed_persistent_and_carries_the_properties_and_headers()
    {
        var consumer = NewConsumer();
        var transport = Create();
        await transport.Topology.DeclareConsumerAsync(consumer, ["order.paid"], TestContext.Current.CancellationToken);
        var envelope = Envelope();

        using var activity = new Activity("test.publish");
        activity.Start();
        await transport.Publisher.PublishAsync(envelope, null, TestContext.Current.CancellationToken);
        activity.Stop();

        await using var channel = await transport.Connection.CreateChannelAsync(TestContext.Current.CancellationToken);
        var got = await channel.BasicGetAsync(RabbitMqTopology.QueueName(consumer), true, TestContext.Current.CancellationToken);
        got.ShouldNotBeNull();
        var properties = got.BasicProperties;
        properties.DeliveryMode.ShouldBe(DeliveryModes.Persistent);
        properties.MessageId.ShouldBe(envelope.MessageId.ToString());
        properties.CorrelationId.ShouldBe("corr-1");
        properties.Type.ShouldBe("order.paid");
        properties.Headers.ShouldNotBeNull();
        Convert.ToInt32(properties.Headers["x-version"], System.Globalization.CultureInfo.InvariantCulture).ShouldBe(1);
        Convert.ToInt32(properties.Headers["x-attempt"], System.Globalization.CultureInfo.InvariantCulture).ShouldBe(1);
        System.Text.Encoding.UTF8.GetString((byte[])properties.Headers["x-tenant"]!).ShouldBe(envelope.TenantId.ToString());
        System.Text.Encoding.UTF8.GetString((byte[])properties.Headers["traceparent"]!).ShouldBe(activity.Id);
        EnvelopeSerializer.Read(got.Body.Span).MessageId.ShouldBe(envelope.MessageId);
    }

    [Fact]
    public async Task A_delivery_reaches_the_handler_with_attempt_one_and_the_trace_context_and_is_acknowledged()
    {
        var consumer = NewConsumer();
        var transport = Create();
        var seen = new ConcurrentQueue<(Guid Id, int Attempt, DateTimeOffset At)>();
        string? traceparent = null;
        transport.Subscriber.Start(consumer, ["order.paid"], (envelope, attempt, _) =>
        {
            traceparent = envelope.Traceparent;
            seen.Enqueue((envelope.MessageId, attempt, DateTimeOffset.UtcNow));
            return Task.FromResult(ConsumerResult.Ack);
        });
        await WaitForAsync(() => _logs.Entries.Any(e => e.Message.Contains(consumer, StringComparison.Ordinal) && e.Message.Contains("is consuming", StringComparison.Ordinal)), "the consumer to listen");
        var envelope = Envelope();

        using var activity = new Activity("test.publish");
        activity.Start();
        await transport.Publisher.PublishAsync(envelope, null, TestContext.Current.CancellationToken);
        activity.Stop();

        await WaitForAsync(() => seen.Count == 1, "the delivery");
        traceparent.ShouldBe(activity.Id);
        seen.Single().Attempt.ShouldBe(1);
        await WaitForAsync(() => MessageCountAsync(transport, RabbitMqTopology.QueueName(consumer)).GetAwaiter().GetResult() == 0, "the queue to be empty");
        await Task.Delay(300, TestContext.Current.CancellationToken);
        seen.Count.ShouldBe(1);
    }

    [Theory]
    [InlineData(1000, 1)]
    [InlineData(1500, 2)]
    public async Task A_retry_result_lands_in_the_nearest_tier_at_or_above_the_delay_and_returns_with_the_next_attempt(int delayMilliseconds, int expectedTierSeconds)
    {
        var consumer = NewConsumer();
        var transport = Create();
        var seen = new ConcurrentQueue<(Guid Id, int Attempt, DateTimeOffset At)>();
        transport.Subscriber.Start(consumer, ["order.paid"], Handler(seen, attempt => attempt < 3 ? ConsumerResult.Retry(TimeSpan.FromMilliseconds(delayMilliseconds)) : ConsumerResult.Ack));
        await WaitForAsync(() => _logs.Entries.Any(e => e.Message.Contains(consumer, StringComparison.Ordinal) && e.Message.Contains("is consuming", StringComparison.Ordinal)), "the consumer to listen");
        var envelope = Envelope();

        await transport.Publisher.PublishAsync(envelope, null, TestContext.Current.CancellationToken);

        await WaitForAsync(() => seen.Count == 3, "three deliveries", TimeSpan.FromSeconds(30));
        var all = seen.ToArray();
        all.Select(s => s.Attempt).ShouldBe([1, 2, 3]);
        all.Select(s => s.Id).Distinct().ShouldHaveSingleItem().ShouldBe(envelope.MessageId);
        (all[1].At - all[0].At).TotalSeconds.ShouldBeGreaterThanOrEqualTo(expectedTierSeconds - 0.2);
        (all[2].At - all[1].At).TotalSeconds.ShouldBeGreaterThanOrEqualTo(expectedTierSeconds - 0.2);
        (all[1].At - all[0].At).TotalSeconds.ShouldBeLessThan(expectedTierSeconds + 6);
    }

    [Fact]
    public async Task A_dead_result_acknowledges_and_is_not_delivered_again()
    {
        var consumer = NewConsumer();
        var transport = Create();
        var seen = new ConcurrentQueue<(Guid Id, int Attempt, DateTimeOffset At)>();
        transport.Subscriber.Start(consumer, ["order.paid"], Handler(seen, _ => ConsumerResult.Dead("test")));
        await WaitForAsync(() => _logs.Entries.Any(e => e.Message.Contains(consumer, StringComparison.Ordinal) && e.Message.Contains("is consuming", StringComparison.Ordinal)), "the consumer to listen");

        await transport.Publisher.PublishAsync(Envelope(), null, TestContext.Current.CancellationToken);

        await WaitForAsync(() => seen.Count == 1, "the delivery");
        await WaitForAsync(() => MessageCountAsync(transport, RabbitMqTopology.QueueName(consumer)).GetAwaiter().GetResult() == 0, "the queue to be empty");
        await Task.Delay(2500, TestContext.Current.CancellationToken);
        seen.Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_replay_goes_to_the_named_consumer_only_and_a_missing_queue_is_a_refusal()
    {
        var target = NewConsumer();
        var other = NewConsumer();
        var transport = Create();
        var targetSeen = new ConcurrentQueue<(Guid Id, int Attempt, DateTimeOffset At)>();
        var otherSeen = new ConcurrentQueue<(Guid Id, int Attempt, DateTimeOffset At)>();
        transport.Subscriber.Start(target, ["order.paid"], Handler(targetSeen));
        transport.Subscriber.Start(other, ["order.paid"], Handler(otherSeen));
        await WaitForAsync(() => _logs.Entries.Count(e => e.Message.Contains("is consuming", StringComparison.Ordinal) && (e.Message.Contains(target, StringComparison.Ordinal) || e.Message.Contains(other, StringComparison.Ordinal))) == 2, "both consumers to listen");

        await transport.Publisher.PublishAsync(Envelope(), target, TestContext.Current.CancellationToken);

        await WaitForAsync(() => targetSeen.Count == 1, "the replay");
        await Task.Delay(500, TestContext.Current.CancellationToken);
        otherSeen.ShouldBeEmpty();
        var refused = await Should.ThrowAsync<MessagePublishException>(() => transport.Publisher.PublishAsync(Envelope(), NewConsumer(), TestContext.Current.CancellationToken));
        refused.ReasonTag.ShouldBe("refused");
    }

    [Fact]
    public async Task A_queue_declared_elsewhere_with_other_arguments_is_logged_as_an_error_and_the_service_goes_on()
    {
        var consumer = NewConsumer();
        var transport = Create();
        await using (var channel = await transport.Connection.CreateChannelAsync(TestContext.Current.CancellationToken))
        {
            await channel.QueueDeclareAsync(RabbitMqTopology.QueueName(consumer), durable: true, exclusive: false, autoDelete: false, cancellationToken: TestContext.Current.CancellationToken);
        }

        var seen = new ConcurrentQueue<(Guid Id, int Attempt, DateTimeOffset At)>();
        transport.Subscriber.Start(consumer, ["order.paid"], Handler(seen));
        await WaitForAsync(() => _logs.Entries.Any(e => e.Level == LogLevel.Error && e.Message.Contains(RabbitMqTopology.QueueName(consumer), StringComparison.Ordinal)), "the mismatch error");
        await WaitForAsync(() => _logs.Entries.Any(e => e.Message.Contains(consumer, StringComparison.Ordinal) && e.Message.Contains("is consuming", StringComparison.Ordinal)), "the consumer to listen");

        await transport.Publisher.PublishAsync(Envelope(), null, TestContext.Current.CancellationToken);

        await WaitForAsync(() => seen.Count == 1, "the delivery through the existing queue");
        _logs.Entries.Where(e => e.Message.Contains("amqp", StringComparison.OrdinalIgnoreCase) || e.Message.Contains("guest", StringComparison.Ordinal)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_cut_connection_recovers_and_nothing_recorded_is_lost()
    {
        var uri = new Uri(_connectionString);
        await using var proxy = new TcpFaultProxy(uri.Host, uri.Port);
        var through = new UriBuilder(uri) { Host = "127.0.0.1", Port = proxy.Port }.Uri.ToString();
        var consumer = NewConsumer();
        var transport = Create(through, publishTimeoutMs: 1000);
        var seen = new ConcurrentQueue<(Guid Id, int Attempt, DateTimeOffset At)>();
        transport.Subscriber.Start(consumer, ["order.paid"], Handler(seen));
        await WaitForAsync(() => _logs.Entries.Any(e => e.Message.Contains(consumer, StringComparison.Ordinal) && e.Message.Contains("is consuming", StringComparison.Ordinal)), "the consumer to listen");
        var before = Envelope();
        await transport.Publisher.PublishAsync(before, null, TestContext.Current.CancellationToken);
        await WaitForAsync(() => seen.Count == 1, "the first delivery");

        proxy.Cut();
        await WaitForAsync(() => transport.State.TransportUnavailable, "the transport to report the cut");
        var during = Envelope();
        await Should.ThrowAsync<MessagePublishException>(() => transport.Publisher.PublishAsync(during, null, TestContext.Current.CancellationToken));

        // The relay keeps the row and publishes again: do the same here until the broker is back.
        proxy.Restore();
        await WaitForAsync(() =>
        {
            try
            {
                transport.Publisher.PublishAsync(during, null, CancellationToken.None).GetAwaiter().GetResult();
                return true;
            }
            catch (MessagePublishException)
            {
                return false;
            }
        }, "a confirmed publish after the restore", TimeSpan.FromSeconds(60));

        await WaitForAsync(() => seen.Any(s => s.Id == during.MessageId), "the delivery after the recovery", TimeSpan.FromSeconds(30));
        await WaitForAsync(() => !transport.State.TransportUnavailable, "the transport to report the recovery");
        seen.Count(s => s.Id == before.MessageId).ShouldBe(1);
    }
}

/// <summary>Collects log entries in memory.</summary>
internal sealed class CapturingLoggerProvider : ILoggerProvider
{
    private readonly ConcurrentQueue<(LogLevel Level, string Message)> _entries = new();

    public IReadOnlyList<(LogLevel Level, string Message)> Entries => [.. _entries];

    public ILogger CreateLogger(string categoryName) => new Capture(_entries);

    public void Dispose()
    {
    }

    private sealed class Capture(ConcurrentQueue<(LogLevel, string)> entries) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            entries.Enqueue((logLevel, formatter(state, exception)));
    }
}
