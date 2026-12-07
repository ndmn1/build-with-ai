using System.Diagnostics.Metrics;

namespace Acme.Ticketing.Application.Caching;

/// <summary>
/// The meter <c>Acme.Ticketing.Cache</c> (contracts/telemetry.md, research R107, OBS-05). Tags are only <c>kind</c>, <c>reason</c> and
/// <c>outcome</c>; no method accepts a tenant, user, item ID, key or content, so cardinality is tiny and nothing can leak.
/// </summary>
public sealed class CacheTelemetry : IDisposable
{
    public const string MeterName = "Acme.Ticketing.Cache";

    private readonly Meter _meter = new(MeterName);
    private readonly Counter<long> _hits;
    private readonly Counter<long> _misses;
    private readonly Counter<long> _fallbacks;
    private readonly Counter<long> _invalidations;

    /// <summary>The meter, so a test can listen to one instance and not to every other one that runs in parallel.</summary>
    public Meter Meter => _meter;

    public CacheTelemetry()
    {
        _hits = _meter.CreateCounter<long>("cache.hits", description: "Reads answered from the cache");
        _misses = _meter.CreateCounter<long>("cache.misses", description: "Reads with no usable cached answer");
        _fallbacks = _meter.CreateCounter<long>("cache.fallbacks", description: "Reads answered from the database because the cache could not be used");
        _invalidations = _meter.CreateCounter<long>("cache.invalidations", description: "Invalidations per affected kind");
    }

    public void RecordHit(CacheKind kind) => _hits.Add(1, Kind(kind));

    public void RecordMiss(CacheKind kind) => _misses.Add(1, Kind(kind));

    public void RecordFallback(CacheKind kind, FallbackReason reason) =>
        _fallbacks.Add(1, Kind(kind), new KeyValuePair<string, object?>("reason", ReasonTag(reason)));

    public void RecordInvalidation(CacheKind kind, InvalidationResult result) =>
        _invalidations.Add(1, Kind(kind), new KeyValuePair<string, object?>("outcome", OutcomeTag(result)));

    public static string ReasonTag(FallbackReason reason) => reason switch
    {
        FallbackReason.Timeout => "timeout",
        FallbackReason.CircuitOpen => "circuit-open",
        FallbackReason.EpochPending => "epoch-pending",
        FallbackReason.Unreadable => "unreadable",
        FallbackReason.ShapeMismatch => "shape-mismatch",
        _ => "error",
    };

    public static string OutcomeTag(InvalidationResult result) => result switch
    {
        InvalidationResult.Done => "done",
        InvalidationResult.EpochRaised => "epoch",
        _ => "failed",
    };

    private static KeyValuePair<string, object?> Kind(CacheKind kind) => new("kind", CacheKeys.TagOf(kind));

    public void Dispose() => _meter.Dispose();
}
