using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Infrastructure.Messaging;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Acme.Ticketing.IntegrationTests.Messaging;

/// <summary>What a test tells the publisher to do, shared by every copy of the service in the test (feature 012 T033).</summary>
public sealed class PublisherControl
{
    private int _calls;

    /// <summary>True: every publish throws <see cref="MessagePublishException"/> with <see cref="FailReason"/> (a broker that is down).</summary>
    private volatile bool _fail;

    public bool Fail
    {
        get => _fail;
        set => _fail = value;
    }

    public string FailReason { get; set; } = "connection";

    /// <summary>Every confirmed publish, in order: the message and the consumer it was aimed at (null for all).</summary>
    public ConcurrentQueue<(Guid MessageId, string? Target)> Published { get; } = new();

    public int Calls => Volatile.Read(ref _calls);

    public void Called() => Interlocked.Increment(ref _calls);

    private readonly ConcurrentDictionary<Guid, byte> _crashOnce = new();

    /// <summary>The next publish of <paramref name="messageId"/> reaches the transport and then reports a failure (the crash window between publish and mark).</summary>
    public void ThrowAfterPublishing(Guid messageId) => _crashOnce[messageId] = 0;

    public bool TakeThrowAfterPublish(Guid messageId) => _crashOnce.TryRemove(messageId, out _);

    public int PublishedCount(Guid messageId) => Published.Count(p => p.MessageId == messageId);
}

/// <summary>Wraps the Memory bus: fails on demand, records what it published.</summary>
public sealed class ControllablePublisher(PublisherControl control, IMessagePublisher inner) : IMessagePublisher
{
    public async Task PublishAsync(MessageEnvelope envelope, string? targetConsumer, CancellationToken cancellationToken)
    {
        control.Called();
        if (control.Fail)
        {
            throw new MessagePublishException(control.FailReason);
        }

        await inner.PublishAsync(envelope, targetConsumer, cancellationToken);
        control.Published.Enqueue((envelope.MessageId, targetConsumer));
        if (control.TakeThrowAfterPublish(envelope.MessageId))
        {
            throw new MessagePublishException("timeout");
        }
    }
}

public static class MessagingTestServices
{
    /// <summary>Puts the controllable publisher in front of the Memory bus of each copy of the service.</summary>
    public static void UseControllablePublisher(this IServiceCollection services, PublisherControl control) =>
        services.AddSingleton<IMessagePublisher>(sp => new ControllablePublisher(control, sp.GetRequiredService<MemoryMessageBus>()));
}

/// <summary>Collects the measurements of one meter instance (not every meter of that name in the process).</summary>
public sealed class MeterCollector : IDisposable
{
    private readonly MeterListener _listener = new();
    private readonly ConcurrentDictionary<string, double> _sums = new();

    public MeterCollector(Meter meter)
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (ReferenceEquals(instrument.Meter, meter))
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => Add(instrument, value, tags, accumulate: instrument is not ObservableGauge<long>));
        _listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => Add(instrument, value, tags, accumulate: instrument is not ObservableGauge<double>));
        _listener.Start();
    }

    /// <summary>The sum of a counter (all tag values) or the last value of a gauge, after asking gauges for their current value.</summary>
    public double Value(string instrument, string? tag = null)
    {
        _listener.RecordObservableInstruments();
        return _sums.Where(s => s.Key.StartsWith(instrument + "|", StringComparison.Ordinal) && (tag is null || s.Key.Contains(tag, StringComparison.Ordinal))).Sum(s => s.Value);
    }

    /// <summary>Every instrument and tag combination seen so far, as <c>name|tag=value,...</c>.</summary>
    public IReadOnlyCollection<string> Keys => [.. _sums.Keys];

    public bool Has(string instrument) => _sums.Keys.Any(k => k.StartsWith(instrument + "|", StringComparison.Ordinal));

    public void Dispose() => _listener.Dispose();

    private void Add(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags, bool accumulate)
    {
        var key = instrument.Name + "|" + string.Join(',', tags.ToArray().Select(t => $"{t.Key}={t.Value}"));
        _sums.AddOrUpdate(key, value, (_, existing) => accumulate ? existing + value : value);
    }
}

public static class OutboxRows
{
    /// <summary>Inserts an unpublished <c>order.paid</c> row with a readable payload for <paramref name="tenantId"/> and returns its message ID.</summary>
    public static async Task<Guid> InsertAsync(string connectionString, Guid tenantId, string type = "order.paid", DateTimeOffset? publishedAt = null, string? payload = null, Guid? id = null)
    {
        var ids = await InsertManyAsync(connectionString, tenantId, 1, type, publishedAt, payload, id);
        return ids[0];
    }

    public static async Task<IReadOnlyList<Guid>> InsertManyAsync(string connectionString, Guid tenantId, int count, string type = "order.paid", DateTimeOffset? publishedAt = null, string? payload = null, Guid? firstId = null)
    {
        var ids = new List<Guid>();
        await using var db = PostgresFixture.CreateDbContext(connectionString, Guid.Empty);
        for (var i = 0; i < count; i++)
        {
            var id = i == 0 && firstId is { } given ? given : Guid.CreateVersion7();
            ids.Add(id);
            db.OutboxMessages.Add(new OutboxMessage
            {
                Id = id,
                TenantId = tenantId,
                Type = type,
                OccurredAt = DateTimeOffset.UtcNow,
                CorrelationId = "corr-test",
                PublishedAt = publishedAt,
                Payload = payload ?? $$"""{"orderId":"{{Guid.NewGuid()}}","eventId":"{{Guid.NewGuid()}}","ticketTypes":[]}""",
            });
        }

        await db.SaveChangesAsync();
        return ids;
    }
}
