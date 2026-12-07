using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace Acme.Ticketing.Application.Caching;

/// <summary>What a cached answer is about. The metric tag <c>kind</c> is <see cref="CacheKeys.TagOf"/>.</summary>
public enum CacheKind
{
    Venue,
    TicketType,
    Event,
}

/// <summary>
/// A group of answers that one token covers (research R98). <see cref="Module"/> is the key segment after the tenant,
/// <see cref="Name"/> the scope's name (<c>venues</c>, <c>events</c>, <c>ticket-types:{eventId}</c>).
/// </summary>
public sealed record CacheScope(Guid TenantId, string Module, string Name)
{
    /// <summary>The scope key: <c>{tenantId}:{module}:scope:{name}:e{epoch}</c>. The tenant ID is written in literal braces.</summary>
    public string Key(long epoch) => string.Create(CultureInfo.InvariantCulture, $"{CacheKeys.TenantSegment(TenantId)}:{Module}:scope:{Name}:e{epoch}");
}

/// <summary>
/// The key of one kept answer: <c>{tenantId}:{module}:{entity}:{id}</c> or <c>{tenantId}:{module}:{entity}:list:{queryHash}</c>.
/// The tenant ID is the first segment (FR-1105).
/// </summary>
public sealed record CacheEntryKey(CacheScope Scope, CacheKind Kind, string Entity, string Suffix)
{
    public string Key => $"{CacheKeys.TenantSegment(Scope.TenantId)}:{Scope.Module}:{Entity}:{Suffix}";
}

/// <summary>Builds scopes, entry keys and the canonical form of a list query (data-model.md "Cache vocabulary").</summary>
public static class CacheKeys
{
    public const string VenuesModule = "venues";

    public const string EventsModule = "events";

    public const string TicketTypesModule = "ticket-types";

    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> QueryProperties = new();

    public static string TenantSegment(Guid tenantId) => "{" + tenantId.ToString("D", CultureInfo.InvariantCulture) + "}";

    public static CacheScope VenuesScope(Guid tenantId) => new(tenantId, VenuesModule, "venues");

    public static CacheScope EventsScope(Guid tenantId) => new(tenantId, EventsModule, "events");

    public static CacheScope TicketTypesScope(Guid tenantId, Guid eventId) =>
        new(tenantId, TicketTypesModule, $"ticket-types:{eventId:D}");

    public static CacheEntryKey Venue(Guid tenantId, Guid id) => new(VenuesScope(tenantId), CacheKind.Venue, "venue", Id(id));

    public static CacheEntryKey VenueList(Guid tenantId, object query) =>
        new(VenuesScope(tenantId), CacheKind.Venue, "venue", ListSuffix(query));

    public static CacheEntryKey Event(Guid tenantId, Guid id) => new(EventsScope(tenantId), CacheKind.Event, "event", Id(id));

    public static CacheEntryKey EventList(Guid tenantId, object query) =>
        new(EventsScope(tenantId), CacheKind.Event, "event", ListSuffix(query));

    public static CacheEntryKey TicketType(Guid tenantId, Guid eventId, Guid id) =>
        new(TicketTypesScope(tenantId, eventId), CacheKind.TicketType, "ticket-type", Id(id));

    public static CacheEntryKey TicketTypeList(Guid tenantId, Guid eventId, object query) =>
        new(TicketTypesScope(tenantId, eventId), CacheKind.TicketType, "ticket-type", ListSuffix(query));

    /// <summary>The <c>kind</c> tag value (contracts/telemetry.md).</summary>
    public static string TagOf(CacheKind kind) => kind switch
    {
        CacheKind.Venue => "venue",
        CacheKind.TicketType => "ticket-type",
        _ => "event",
    };

    /// <summary>
    /// <c>name=value</c> pairs of every public property of the query, sorted by name and joined with <c>|</c>: null is empty,
    /// dates are <c>O</c> in UTC, numbers and booleans use the invariant culture, and strings are percent-encoded so a value
    /// can never imitate a separator. Properties are found by reflection, so a new filter joins the form by itself.
    /// </summary>
    public static string CanonicalForm(object query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var properties = QueryProperties.GetOrAdd(
            query.GetType(),
            static type => [.. type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.GetIndexParameters().Length == 0 && p.CanRead)
                .OrderBy(p => p.Name, StringComparer.Ordinal)]);
        return string.Join('|', properties.Select(p => $"{p.Name}={Format(p.GetValue(query))}"));
    }

    public static string QueryHash(object query) =>
        Base64Url.EncodeToString(SHA256.HashData(Encoding.UTF8.GetBytes(CanonicalForm(query))));

    private static string ListSuffix(object query) => $"list:{QueryHash(query)}";

    private static string Id(Guid id) => id.ToString("D", CultureInfo.InvariantCulture);

    private static string Format(object? value) => value switch
    {
        null => string.Empty,
        DateTimeOffset offset => offset.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
        DateTime time => time.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
        string text => Uri.EscapeDataString(text),
        Guid id => Id(id),
        Enum e => e.ToString(),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => Uri.EscapeDataString(value.ToString() ?? string.Empty),
    };
}
