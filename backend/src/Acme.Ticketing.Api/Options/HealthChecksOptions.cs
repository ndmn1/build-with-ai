using System.Net;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Api.Options;

/// <summary>
/// Settings section <c>HealthChecks</c> (OBS-04). Callers from <see cref="InternalNetworks"/> get the
/// detailed health JSON; everyone else gets only the status text. Named with an "s" to avoid clashing
/// with ASP.NET Core's <c>HealthCheckOptions</c>.
/// </summary>
public sealed class HealthChecksOptions
{
    public const string SectionName = "HealthChecks";

    public static readonly IReadOnlyList<string> DefaultInternalNetworks = ["127.0.0.1/32", "::1/128"];

    /// <summary>CIDR ranges. Defaults to loopback only when not configured.</summary>
    public IList<string> InternalNetworks { get; } = [];

    public bool IsInternal(IPAddress? address)
    {
        if (address is null)
        {
            return false;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        foreach (var cidr in InternalNetworks)
        {
            if (IPNetwork.TryParse(cidr, out var network) && network.Contains(address))
            {
                return true;
            }
        }

        return false;
    }
}

public sealed class HealthChecksOptionsSetup : IPostConfigureOptions<HealthChecksOptions>
{
    public void PostConfigure(string? name, HealthChecksOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.InternalNetworks.Count == 0)
        {
            foreach (var network in HealthChecksOptions.DefaultInternalNetworks)
            {
                options.InternalNetworks.Add(network);
            }
        }
    }
}

public sealed class HealthChecksOptionsValidator : IValidateOptions<HealthChecksOptions>
{
    public ValidateOptionsResult Validate(string? name, HealthChecksOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var invalid = options.InternalNetworks.Where(n => !IPNetwork.TryParse(n, out _)).ToList();
        return invalid.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail($"HealthChecks:InternalNetworks contains invalid CIDR value(s): {string.Join(", ", invalid)}.");
    }
}
