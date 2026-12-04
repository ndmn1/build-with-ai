using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Api.Security;

/// <summary>
/// Settings section <c>RateLimiting</c> (contracts/configuration.md "Rate limiting", research R32): one fixed
/// window per signed-in user and one per network address for anonymous or rejected credentials. Changes apply
/// on restart.
/// </summary>
public sealed class RateLimitingOptions
{
    public const string SectionName = "RateLimiting";

    public RateLimitWindow Authenticated { get; set; } = new() { PermitLimit = 100, WindowSeconds = 60 };

    public RateLimitWindow Anonymous { get; set; } = new() { PermitLimit = 30, WindowSeconds = 60 };

    /// <summary>The <c>purchase</c> policy on placing and paying orders, per signed-in user, on top of the global limit (FR-324).</summary>
    public RateLimitWindow Purchase { get; set; } = new() { PermitLimit = 10, WindowSeconds = 60 };

    /// <summary>The <c>check-in</c> policy on the check-in action, per signed-in user, on top of the global limit; high for a busy entrance (feature 006 FR-518).</summary>
    public RateLimitWindow CheckIn { get; set; } = new() { PermitLimit = 120, WindowSeconds = 60 };
}

/// <summary>At most <see cref="PermitLimit"/> requests per <see cref="WindowSeconds"/>.</summary>
public sealed class RateLimitWindow
{
    public const int MaxPermitLimit = 100_000;

    public const int MaxWindowSeconds = 3_600;

    public int PermitLimit { get; set; }

    public int WindowSeconds { get; set; }
}

public sealed class RateLimitingOptionsValidator : IValidateOptions<RateLimitingOptions>
{
    public ValidateOptionsResult Validate(string? name, RateLimitingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();
        Check(options.Authenticated, nameof(RateLimitingOptions.Authenticated), failures);
        Check(options.Anonymous, nameof(RateLimitingOptions.Anonymous), failures);
        Check(options.Purchase, nameof(RateLimitingOptions.Purchase), failures);
        Check(options.CheckIn, nameof(RateLimitingOptions.CheckIn), failures);
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static void Check(RateLimitWindow? window, string caller, List<string> failures)
    {
        var prefix = $"{RateLimitingOptions.SectionName}:{caller}";
        if (window is null)
        {
            failures.Add($"{prefix} is required.");
            return;
        }

        if (window.PermitLimit is < 1 or > RateLimitWindow.MaxPermitLimit)
        {
            failures.Add($"{prefix}:{nameof(RateLimitWindow.PermitLimit)} must be between 1 and {RateLimitWindow.MaxPermitLimit}.");
        }

        if (window.WindowSeconds is < 1 or > RateLimitWindow.MaxWindowSeconds)
        {
            failures.Add($"{prefix}:{nameof(RateLimitWindow.WindowSeconds)} must be between 1 and {RateLimitWindow.MaxWindowSeconds}.");
        }
    }
}
