using System.Collections.Frozen;
using Acme.Ticketing.Application.Abstractions;
using NodaTime;

namespace Acme.Ticketing.Infrastructure.TimeZones;

/// <summary>
/// <see cref="ITimeZoneCatalog"/> over NodaTime's embedded IANA time zone database (research R42). The data ships with
/// the package, so validation is the same on developer machines, in CI and in the chiseled container, which has no
/// OS time zone data. The package version is the data version.
/// </summary>
public sealed class NodaTimeZoneCatalog : ITimeZoneCatalog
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
}
