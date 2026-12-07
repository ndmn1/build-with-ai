using System.Collections.Frozen;
using Acme.Ticketing.Application.Abstractions;
using NodaTime;

namespace Acme.Ticketing.Infrastructure.TimeZones;

/// <summary>
/// <see cref="ITimeZoneCatalog"/> over NodaTime's embedded IANA time zone database (research R42). The data ships with
/// the package, so validation is the same on developer machines, in CI and in the chiseled container, which has no
/// OS time zone data. The package version is the data version.
/// </summary>
public sealed class NodaTimeZoneCatalog : ITimeZoneCatalog, ITimeZoneConverter
{
    private readonly FrozenDictionary<string, string> _idsIgnoringCase =
        DateTimeZoneProviders.Tzdb.Ids.ToFrozenDictionary(id => id, id => id, StringComparer.OrdinalIgnoreCase);

    public bool TryGetCanonicalId(string? input, out string canonicalId)
    {
        var candidate = input?.Trim();
        if (!string.IsNullOrEmpty(candidate) && _idsIgnoringCase.TryGetValue(candidate, out var id))
        {
            canonicalId = id;
            return true;
        }

        canonicalId = string.Empty;
        return false;
    }

    /// <summary>The wall-clock time of <paramref name="instant"/> in the zone; an unknown zone gives UTC (feature 012, research R125).</summary>
    public DateTimeOffset ToZone(DateTimeOffset instant, string timeZoneId)
    {
        var zone = !string.IsNullOrWhiteSpace(timeZoneId) && TryGetCanonicalId(timeZoneId, out var id)
            ? DateTimeZoneProviders.Tzdb[id]
            : DateTimeZone.Utc;
        return Instant.FromDateTimeOffset(instant).InZone(zone).ToDateTimeOffset();
    }
}
