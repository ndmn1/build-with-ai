using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Api.Options;

/// <summary>Settings section <c>OpenTelemetry</c> (OBS-05). Export is off unless an endpoint is set.</summary>
public sealed class OpenTelemetryOptions
{
    public const string SectionName = "OpenTelemetry";

    public string? OtlpEndpoint { get; set; }

    [Required(ErrorMessage = "OpenTelemetry:ServiceName must not be empty.")]
    public string ServiceName { get; set; } = "acme-ticketing-api";

    /// <summary>The endpoint as an absolute http(s) URI, or null when unset or not a valid http(s) URI.</summary>
    public Uri? OtlpEndpointUri =>
        Uri.TryCreate(OtlpEndpoint, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? uri
            : null;
}

public sealed class OpenTelemetryOptionsValidator : IValidateOptions<OpenTelemetryOptions>
{
    public ValidateOptionsResult Validate(string? name, OpenTelemetryOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return !string.IsNullOrWhiteSpace(options.OtlpEndpoint) && options.OtlpEndpointUri is null
            ? ValidateOptionsResult.Fail($"OpenTelemetry:OtlpEndpoint '{options.OtlpEndpoint}' must be an absolute http or https URI, for example http://localhost:4317.")
            : ValidateOptionsResult.Success;
    }
}
