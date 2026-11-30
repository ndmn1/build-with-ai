using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Api.Security;

/// <summary>
/// Settings section <c>Identity</c>: the names of the claims the service reads, which differ per identity
/// provider, and the clock skew allowed when checking token lifetimes (contracts/configuration.md
/// "Identity claims", research R25). Email claims are never read.
/// </summary>
public sealed class IdentityOptions
{
    public const string SectionName = "Identity";

    public const int MinClockSkewSeconds = 0;

    public const int MaxClockSkewSeconds = 300;

    /// <summary>Longest user identifier accepted: the length of the <c>created_by</c> / <c>updated_by</c> columns.</summary>
    public const int MaxUserIdLength = 100;

    public IdentityClaimNames Claims { get; set; } = new();

    public int ClockSkewSeconds { get; set; } = 60;
}

/// <summary>Claim names (<c>Identity:Claims:*</c>). Defaults match <c>dotnet user-jwts</c> and most OIDC providers.</summary>
public sealed class IdentityClaimNames
{
    public string UserId { get; set; } = "sub";

    public string DisplayName { get; set; } = "name";

    public string Tenant { get; set; } = "tenant_id";

    public string Roles { get; set; } = "role";
}

public sealed class IdentityOptionsValidator : IValidateOptions<IdentityOptions>
{
    public ValidateOptionsResult Validate(string? name, IdentityOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();
        var claims = options.Claims ?? new IdentityClaimNames();

        RequireName(claims.UserId, nameof(IdentityClaimNames.UserId), failures);
        RequireName(claims.DisplayName, nameof(IdentityClaimNames.DisplayName), failures);
        RequireName(claims.Tenant, nameof(IdentityClaimNames.Tenant), failures);
        RequireName(claims.Roles, nameof(IdentityClaimNames.Roles), failures);

        if (options.ClockSkewSeconds is < IdentityOptions.MinClockSkewSeconds or > IdentityOptions.MaxClockSkewSeconds)
        {
            failures.Add($"{IdentityOptions.SectionName}:{nameof(IdentityOptions.ClockSkewSeconds)} must be between "
                + $"{IdentityOptions.MinClockSkewSeconds} and {IdentityOptions.MaxClockSkewSeconds}.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static void RequireName(string? value, string key, List<string> failures)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            failures.Add($"{IdentityOptions.SectionName}:{nameof(IdentityOptions.Claims)}:{key} must name a claim.");
        }
    }
}
