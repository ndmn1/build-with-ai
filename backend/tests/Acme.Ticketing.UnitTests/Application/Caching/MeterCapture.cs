using System.Diagnostics.Metrics;
using Acme.Ticketing.Application.Caching;

namespace Acme.Ticketing.UnitTests.Application.Caching;

/// <summary>Records the measurements of the cache meter, as (instrument, tags) lines.</summary>
public sealed class MeterCapture : IDisposable
{
    private readonly MeterListener _listener = new();
    private readonly List<string> _lines = [];

    public MeterCapture(CacheTelemetry telemetry)
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (ReferenceEquals(instrument.Meter, telemetry.Meter))
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            lock (_lines)
            {
                _lines.Add($"{instrument.Name}:{string.Join(',', tags.ToArray().Select(t => $"{t.Key}={t.Value}"))}:{value}");
            }
        });
        _listener.Start();
    }

    public IReadOnlyList<string> Lines
    {
        get
        {
            lock (_lines)
            {
                return [.. _lines];
            }
        }
    }

    public int Count(string instrument) => Lines.Count(l => l.StartsWith(instrument + ":", StringComparison.Ordinal));

    public void Dispose() => _listener.Dispose();
}
