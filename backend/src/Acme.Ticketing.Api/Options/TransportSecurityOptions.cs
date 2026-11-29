using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Api.Options;

/// <summary>
/// Settings section <c>ForwardedHeaders</c>: set <see cref="Enabled"/> behind a TLS-terminating proxy so
/// the original scheme and client address are used (research R15). Only <c>X-Forwarded-For</c> and
/// <c>X-Forwarded-Proto</c> are read, and only from a proxy inside <see cref="KnownNetworks"/>; a caller
/// that reaches the container directly can't set the client address or scheme.
/// </summary>
public sealed class ForwardedHeadersSettings
{
    public const string SectionName = "ForwardedHeaders";

    public bool Enabled { get; set; }

    /// <summary>CIDR ranges of the trusted proxies. At least one is required when <see cref="Enabled"/> is set.</summary>
    public IList<string> KnownNetworks { get; } = [];
}

public sealed class ForwardedHeadersSettingsValidator : IValidateOptions<ForwardedHeadersSettings>
{
    public ValidateOptionsResult Validate(string? name, ForwardedHeadersSettings options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var invalid = options.KnownNetworks.Where(n => !IPNetwork.TryParse(n, out _)).ToList();
        if (invalid.Count > 0)
        {
            return ValidateOptionsResult.Fail($"ForwardedHeaders:KnownNetworks contains invalid CIDR value(s): {string.Join(", ", invalid)}.");
        }

        return options.Enabled && options.KnownNetworks.Count == 0
            ? ValidateOptionsResult.Fail("ForwardedHeaders:KnownNetworks must list the trusted proxy CIDR range(s) when ForwardedHeaders:Enabled is true.")
            : ValidateOptionsResult.Success;
    }
}

/// <summary>Settings section <c>HttpsRedirection</c> (API-13).</summary>
public sealed class HttpsRedirectionSettings
{
    public const string SectionName = "HttpsRedirection";

    [Range(1, 65535, ErrorMessage = "HttpsRedirection:HttpsPort must be between 1 and 65535.")]
    public int? HttpsPort { get; set; }
}
