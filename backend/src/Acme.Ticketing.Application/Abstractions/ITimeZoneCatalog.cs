namespace Acme.Ticketing.Application.Abstractions;

/// <summary>
/// The IANA time zone database the service validates venue time zones against (research R42). Implemented in
/// Infrastructure over a database embedded in the service, so validation doesn't depend on the host's time zone
/// data (the container image has none).
/// </summary>
public interface ITimeZoneCatalog
{
    /// <summary>
    /// True when <paramref name="input"/> names a time zone, ignoring case; <paramref name="canonicalId"/> is then the
    /// database's spelling (<c>europe/berlin</c> → <c>Europe/Berlin</c>). Blank and <see langword="null"/> input gives false.
    /// </summary>
    bool TryGetCanonicalId(string? input, out string canonicalId);
}
