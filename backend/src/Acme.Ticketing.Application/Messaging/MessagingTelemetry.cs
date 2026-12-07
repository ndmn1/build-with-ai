using System.Diagnostics.Metrics;
using Acme.Ticketing.Domain.DomainEvents;

namespace Acme.Ticketing.Application.Messaging;

/// <summary>
/// The meter <c>Acme.Ticketing.Messaging</c> (feature 012 contracts/telemetry.md, OBS-05, FR-1235). Tags come from closed lists; no
/// method accepts a tenant, user, recipient, order ID, ticket code or content, so nothing can leak and cardinality is tiny.
/// </summary>
public sealed class MessagingTelemetry : IDisposable
{
    public const string MeterName = "Acme.Ticketing.Messaging";

    public const string Other = "other";

    private static readonly string[] KnownConsumers = ["notifications", "live-updates"];

    private static readonly string[] PublishFailureReasons = ["timeout", "refused", "breaker-open", "connection"];

    private readonly Meter _meter = new(MeterName);
    private readonly Counter<long> _recorded;
    private readonly Counter<long> _published;
    private readonly Counter<long> _publishFailures;
    private readonly Counter<long> _deliveries;
    private readonly Histogram<double> _duration;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, long> _dead = new(StringComparer.Ordinal);
    private long _pending;
    private double _oldestAgeSeconds;

    public MessagingTelemetry()
    {
        _recorded = _meter.CreateCounter<long>("messaging.events.recorded", description: "Outbox rows written");
        _published = _meter.CreateCounter<long>("messaging.events.published", description: "Events confirmed by the broker");
        _publishFailures = _meter.CreateCounter<long>("messaging.events.publish_failures", description: "Relay failures");
        _deliveries = _meter.CreateCounter<long>("messaging.consumer.deliveries", description: "Deliveries per outcome");
        _duration = _meter.CreateHistogram<double>("messaging.consumer.duration", "ms", "Handler time");
        _meter.CreateObservableGauge("messaging.outbox.pending", () => Interlocked.Read(ref _pending), description: "Unpublished outbox rows");
        _meter.CreateObservableGauge("messaging.outbox.oldest_age", ReadOldestAge, "s", "Age of the oldest unpublished row");
        _meter.CreateObservableGauge("messaging.dead.count", ReadDead, description: "Dead events not removed");
    }

    /// <summary>The meter, so a test can listen to one instance and not to every other one that runs in parallel.</summary>
    public Meter Meter => _meter;

    public void RecordRecorded(string type) => _recorded.Add(1, Tag("type", EventType(type)));

    public void RecordPublished(string type) => _published.Add(1, Tag("type", EventType(type)));

    public void RecordPublishFailure(string reason) =>
        _publishFailures.Add(1, Tag("reason", Array.IndexOf(PublishFailureReasons, reason) >= 0 ? reason : "connection"));

    public void RecordDelivery(string consumer, DeliveryOutcome outcome) =>
        _deliveries.Add(1, Tag("consumer", Consumer(consumer)), Tag("outcome", OutcomeTag(outcome)));

    public void RecordDuration(string consumer, TimeSpan elapsed) =>
        _duration.Record(elapsed.TotalMilliseconds, Tag("consumer", Consumer(consumer)));

    /// <summary>Sampled by the relay.</summary>
    public void SetOutboxStats(int pending, TimeSpan? oldestAge)
    {
        Interlocked.Exchange(ref _pending, pending);
        lock (_gate)
        {
            _oldestAgeSeconds = oldestAge?.TotalSeconds ?? 0;
        }
    }

    public void SetDeadCount(string consumer, long count)
    {
        lock (_gate)
        {
            _dead[Consumer(consumer)] = count;
        }
    }

    public static string OutcomeTag(DeliveryOutcome outcome) => outcome switch
    {
        DeliveryOutcome.Processed => "processed",
        DeliveryOutcome.Duplicate => "duplicate",
        DeliveryOutcome.Retried => "retried",
        DeliveryOutcome.Dead => "dead",
        _ => "skipped",
    };

    public void Dispose() => _meter.Dispose();

    private static string EventType(string type) => DomainEventTypeList.Contains(type) ? type : Other;

    private static string Consumer(string consumer) => Array.IndexOf(KnownConsumers, consumer) >= 0 ? consumer : Other;

    private static KeyValuePair<string, object?> Tag(string key, string value) => new(key, value);

    private double ReadOldestAge()
    {
        lock (_gate)
        {
            return _oldestAgeSeconds;
        }
    }

    private IEnumerable<Measurement<long>> ReadDead()
    {
        lock (_gate)
        {
            return [.. _dead.Select(pair => new Measurement<long>(pair.Value, Tag("consumer", pair.Key)))];
        }
    }

    private static readonly string[] DomainEventTypeList =
    [
        DomainEventTypes.TicketPurchased, DomainEventTypes.OrderPaid, DomainEventTypes.OrderCancelled, DomainEventTypes.OrderRefunded,
        DomainEventTypes.OrderExpired, DomainEventTypes.CheckInAdmitted, DomainEventTypes.EventChanged,
    ];
}

/// <summary>The per-delivery outcomes of <c>messaging.consumer.deliveries</c> (a closed list).</summary>
public enum DeliveryOutcome
{
    Processed,
    Duplicate,
    Retried,
    Dead,
    Skipped,
}
