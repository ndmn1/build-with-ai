using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Api.Security;

/// <summary>
/// Settings section <c>Cors</c> (contracts/configuration.md "CORS", research R33, API-12). The default is no
/// origin at all: the frontends call the API through a backend-for-frontend (FE07), not from the browser.
/// </summary>
public sealed class CorsOptions
{
    public const string SectionName = "Cors";

    public const string AnyOrigin = "*";

    public const int MaxPreflightMaxAgeSeconds = 86_400;

    /// <summary>Bare <c>http</c>/<c>https</c> origins such as <c>https://portal.acme.example</c>, or <c>*</c> (not advised).</summary>
    public IList<string> AllowedOrigins { get; } = [];

    public bool AllowCredentials { get; set; }

    public int PreflightMaxAgeSeconds { get; set; } = 600;
}

public sealed class CorsOptionsValidator : IValidateOptions<CorsOptions>
{
    private const string Origins = $"{CorsOptions.SectionName}:{nameof(CorsOptions.AllowedOrigins)}";
    private const string Credentials = $"{CorsOptions.SectionName}:{nameof(CorsOptions.AllowCredentials)}";

    public ValidateOptionsResult Validate(string? name, CorsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();

        var invalid = options.AllowedOrigins.Where(o => o != CorsOptions.AnyOrigin && !IsBareOrigin(o)).ToList();
        if (invalid.Count > 0)
        {
            failures.Add($"{Origins} must contain absolute http or https origins without path, query or trailing slash "
                + $"(for example https://portal.acme.example), or *. Invalid: '{string.Join("', '", invalid)}'.");
        }

        if (options.AllowCredentials && options.AllowedOrigins.Contains(CorsOptions.AnyOrigin))
        {
            failures.Add($"{Origins} contains '*' while {Credentials} is true: any website could call the API with the user's credentials. "
                + "List the allowed origins instead.");
        }

        if (options.PreflightMaxAgeSeconds is < 0 or > CorsOptions.MaxPreflightMaxAgeSeconds)
        {
            failures.Add($"{CorsOptions.SectionName}:{nameof(CorsOptions.PreflightMaxAgeSeconds)} must be between 0 and {CorsOptions.MaxPreflightMaxAgeSeconds}.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    /// <summary><c>scheme://host[:port]</c> and nothing else, the form a browser sends in <c>Origin</c>.</summary>
    private static bool IsBareOrigin(string? origin) =>
        Uri.TryCreate(origin, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
        && string.IsNullOrEmpty(uri.UserInfo)
        && string.Equals(origin, uri.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase);
}
