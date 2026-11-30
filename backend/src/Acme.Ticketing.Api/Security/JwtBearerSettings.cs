using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Api.Security;

/// <summary>
/// A typed, validated mirror of the framework's <c>Authentication:Schemes:Bearer</c> section, which the JWT
/// bearer handler binds itself (contracts/configuration.md "Authentication", research R23, CB-04). It exists
/// only to fail startup on settings the handler would accept silently.
/// </summary>
public sealed class JwtBearerSettings
{
    public const string SectionName = "Authentication:Schemes:Bearer";

    public string? Authority { get; set; }

    public IList<string> ValidAudiences { get; } = [];

    public string? ValidIssuer { get; set; }

    public bool RequireHttpsMetadata { get; set; } = true;

    /// <summary>Local signing keys written by <c>dotnet user-jwts</c>. Development and Testing only.</summary>
    public IList<SigningKeySetting> SigningKeys { get; } = [];

    /// <summary>One <c>SigningKeys</c> entry; only its presence matters here.</summary>
    public sealed class SigningKeySetting
    {
        public string? Issuer { get; set; }

        public string? Value { get; set; }
    }
}

/// <summary>
/// Development and Testing may use local signing keys and plain-HTTP metadata; every other environment must
/// name an <c>https</c> authority and may not carry keys (FR-102, FR-105).
/// </summary>
public sealed class JwtBearerSettingsValidator(IHostEnvironment environment) : IValidateOptions<JwtBearerSettings>
{
    private const string Prefix = JwtBearerSettings.SectionName + ":";

    public ValidateOptionsResult Validate(string? name, JwtBearerSettings options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();

        if (!options.ValidAudiences.Any(a => !string.IsNullOrWhiteSpace(a)) || options.ValidAudiences.Any(string.IsNullOrWhiteSpace))
        {
            failures.Add($"{Prefix}{nameof(JwtBearerSettings.ValidAudiences)} must list at least one audience, with no empty values.");
        }

        var hasAuthority = !string.IsNullOrWhiteSpace(options.Authority);
        if (hasAuthority && !Uri.TryCreate(options.Authority, UriKind.Absolute, out _))
        {
            failures.Add($"{Prefix}{nameof(JwtBearerSettings.Authority)} must be an absolute URI.");
        }

        if (!LocalCredentials.AreAllowedIn(environment))
        {
            if (!hasAuthority
                || !Uri.TryCreate(options.Authority, UriKind.Absolute, out var authority)
                || authority.Scheme != Uri.UriSchemeHttps)
            {
                failures.Add($"{Prefix}{nameof(JwtBearerSettings.Authority)} must be an absolute https URI of the identity provider in {environment.EnvironmentName}.");
            }

            if (options.SigningKeys.Count > 0)
            {
                failures.Add($"{Prefix}{nameof(JwtBearerSettings.SigningKeys)} are local development keys and are not allowed in {environment.EnvironmentName}.");
            }

            if (!options.RequireHttpsMetadata)
            {
                failures.Add($"{Prefix}{nameof(JwtBearerSettings.RequireHttpsMetadata)} must be true in {environment.EnvironmentName}.");
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}

/// <summary>Where local credentials (<c>dotnet user-jwts</c> keys, plain-HTTP metadata) are allowed.</summary>
public static class LocalCredentials
{
    public const string TestingEnvironment = "Testing";

    public static bool AreAllowedIn(IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return environment.IsDevelopment() || environment.IsEnvironment(TestingEnvironment);
    }
}
