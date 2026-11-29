using System.ComponentModel.DataAnnotations;

namespace Acme.Ticketing.Api.Options;

/// <summary>
/// Settings section <c>ForwardedHeaders</c>: set <see cref="Enabled"/> behind a TLS-terminating proxy so
/// the original scheme and client address are used (research R15).
/// </summary>
public sealed class ForwardedHeadersSettings
{
    public const string SectionName = "ForwardedHeaders";

    public bool Enabled { get; set; }
}

/// <summary>Settings section <c>HttpsRedirection</c> (API-13).</summary>
public sealed class HttpsRedirectionSettings
{
    public const string SectionName = "HttpsRedirection";

    [Range(1, 65535, ErrorMessage = "HttpsRedirection:HttpsPort must be between 1 and 65535.")]
    public int? HttpsPort { get; set; }
}
