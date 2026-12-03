using System.Text.Json.Serialization;

namespace Acme.Ticketing.Api.Infrastructure;

/// <summary>The success response shape for every endpoint: <c>{ "data": ..., "meta": { ... } }</c> (API-05).</summary>
public sealed record Envelope<T>(T Data, EnvelopeMeta Meta);

/// <summary>
/// Response metadata. Empty (<c>{}</c>) for a single resource; holds the paging fields for a list, plus any
/// list-specific values (<see cref="Extra"/>, for example the ticket type list's <c>ticketsOffered</c>; research R47).
/// </summary>
public sealed record EnvelopeMeta
{
    public static EnvelopeMeta Empty { get; } = new();

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Page { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? PageSize { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TotalCount { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TotalPages { get; init; }

    /// <summary>Written as further <c>meta</c> properties next to the paging fields; nothing when null.</summary>
    [JsonExtensionData]
    public IDictionary<string, object>? Extra { get; init; }
}
