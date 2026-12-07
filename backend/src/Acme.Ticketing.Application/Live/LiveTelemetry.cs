using System.Diagnostics.Metrics;

namespace Acme.Ticketing.Application.Live;

/// <summary>
/// The meter <c>Acme.Ticketing.Live</c> (feature 012 contracts/telemetry.md, OBS-05, FR-1235). Tags come from closed lists; no method
/// accepts a tenant, user, event, connection or content.
/// </summary>
public sealed class LiveTelemetry : IDisposable
{
    public const string MeterName = "Acme.Ticketing.Live";

    private static readonly string[] RefusalReasons = ["user-limit", "organizer-limit"];

    private static readonly string[] DropReasons = ["timeout", "backplane", "too-large", "organizer-inactive"];

    private readonly Meter _meter = new(MeterName);
    private readonly UpDownCounter<long> _subscribers;
    private readonly Counter<long> _refused;
    private readonly Counter<long> _sent;
    private readonly Counter<long> _dropped;
    private readonly Counter<long> _coalesced;

    public LiveTelemetry()
    {
        _subscribers = _meter.CreateUpDownCounter<long>("live.subscribers", description: "Connections on this copy");
        _refused = _meter.CreateCounter<long>("live.subscribers.refused", description: "Connections refused at connect");
        _sent = _meter.CreateCounter<long>("live.updates.sent", description: "Updates handed to the hub");
        _dropped = _meter.CreateCounter<long>("live.updates.dropped", description: "Updates not delivered");
        _coalesced = _meter.CreateCounter<long>("live.updates.coalesced", description: "Updates replaced by a newer one before sending");
    }

    public Meter Meter => _meter;

    public void SubscriberConnected() => _subscribers.Add(1);

    public void SubscriberDisconnected() => _subscribers.Add(-1);

    public void RecordRefused(string reason) =>
        _refused.Add(1, Tag("reason", Array.IndexOf(RefusalReasons, reason) >= 0 ? reason : "user-limit"));

    public void RecordSent(string kind) => _sent.Add(1, Tag("kind", Kind(kind)));

    public void RecordDropped(string reason) =>
        _dropped.Add(1, Tag("reason", Array.IndexOf(DropReasons, reason) >= 0 ? reason : "backplane"));

    public void RecordCoalesced(string kind) => _coalesced.Add(1, Tag("kind", Kind(kind)));

    public void Dispose() => _meter.Dispose();

    private static string Kind(string kind) => LiveKinds.IsKind(kind) ? kind : "other";

    private static KeyValuePair<string, object?> Tag(string key, string value) => new(key, value);
}
