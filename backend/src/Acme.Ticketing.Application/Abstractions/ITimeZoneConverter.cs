namespace Acme.Ticketing.Application.Abstractions;

/// <summary>
/// Converts an instant to the wall-clock time of an IANA time zone (a notification shows dates in the event's zone, research R125).
/// Implemented in Infrastructure beside <see cref="ITimeZoneCatalog"/>, over the same embedded database. An unknown zone gives UTC.
/// </summary>
public interface ITimeZoneConverter
{
    DateTimeOffset ToZone(DateTimeOffset instant, string timeZoneId);
}
