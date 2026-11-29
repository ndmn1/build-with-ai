using System.ComponentModel.DataAnnotations;

namespace Acme.Ticketing.Api.Options;

/// <summary>Settings section <c>RequestLimits</c> (API-13, clarification Q5).</summary>
public sealed class RequestLimitsOptions
{
    public const string SectionName = "RequestLimits";

    [Range(typeof(long), "1024", "104857600", ErrorMessage = "RequestLimits:MaxRequestBodySizeBytes must be between 1024 and 104857600.")]
    public long MaxRequestBodySizeBytes { get; set; } = 1_048_576;

    [Range(1, 300, ErrorMessage = "RequestLimits:TimeoutSeconds must be between 1 and 300.")]
    public int TimeoutSeconds { get; set; } = 30;
}
