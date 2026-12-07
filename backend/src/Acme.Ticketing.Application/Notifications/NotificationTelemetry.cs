using System.Diagnostics.Metrics;

namespace Acme.Ticketing.Application.Notifications;

/// <summary>
/// The meter <c>Acme.Ticketing.Notifications</c> (feature 012 contracts/telemetry.md, OBS-05, FR-1235). Tags come from closed lists;
/// no method accepts a tenant, user, recipient, order ID, ticket code or content.
/// </summary>
public sealed class NotificationTelemetry : IDisposable
{
    public const string MeterName = "Acme.Ticketing.Notifications";

    private static readonly string[] Statuses = ["queued", "sent", "retrying", "failed", "skipped"];

    private static readonly string[] Results = ["sent", "transient", "permanent"];

    private readonly Meter _meter = new(MeterName);
    private readonly Counter<long> _messages;
    private readonly Histogram<double> _sendDuration;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, int> _breaker = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _depth = new(StringComparer.Ordinal);

    public NotificationTelemetry()
    {
        _messages = _meter.CreateCounter<long>("notifications.messages", description: "Notification state changes");
        _sendDuration = _meter.CreateHistogram<double>("notifications.send.duration", "ms", "Provider call time");
        _meter.CreateObservableGauge("notifications.breaker.state", () => Read(_breaker, static v => v), description: "0 closed, 1 half-open, 2 open");
        _meter.CreateObservableGauge("notifications.queue.depth", () => Read(_depth, static v => v), description: "Rows queued or retrying and due");
    }

    public Meter Meter => _meter;

    public void RecordMessage(string channel, string status, string? reason) =>
        _messages.Add(
            1,
            Tag("channel", Channel(channel)),
            Tag("status", Array.IndexOf(Statuses, status) >= 0 ? status : "failed"),
            Tag("reason", reason is not null && ReasonCodes.IsKnown(reason) ? reason : "none"));

    public void RecordSend(string channel, string result, TimeSpan elapsed) =>
        _sendDuration.Record(elapsed.TotalMilliseconds, Tag("channel", Channel(channel)), Tag("result", Array.IndexOf(Results, result) >= 0 ? result : "permanent"));

    /// <summary>0 closed, 1 half-open, 2 open.</summary>
    public void SetBreakerState(string channel, int state)
    {
        lock (_gate)
        {
            _breaker[Channel(channel)] = Math.Clamp(state, 0, 2);
        }
    }

    public void SetQueueDepth(string channel, long depth)
    {
        lock (_gate)
        {
            _depth[Channel(channel)] = Math.Max(0, depth);
        }
    }

    public void Dispose() => _meter.Dispose();

    private static string Channel(string channel) => Domain.Notifications.ChannelRules.IsChannelId(channel) ? channel : "other";

    private static KeyValuePair<string, object?> Tag(string key, string value) => new(key, value);

    private IEnumerable<Measurement<T>> Read<T, TSource>(Dictionary<string, TSource> source, Func<TSource, T> convert)
        where T : struct
    {
        lock (_gate)
        {
            return [.. source.Select(pair => new Measurement<T>(convert(pair.Value), Tag("channel", pair.Key)))];
        }
    }
}
