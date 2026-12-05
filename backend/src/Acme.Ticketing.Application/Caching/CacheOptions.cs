using System.Globalization;
using Acme.Ticketing.Application.Orders;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Application.Caching;

/// <summary>
/// Settings section <c>Cache</c> (feature 011 contracts/settings.md, research R106, CB-04). Off by default; while off, nothing
/// but <see cref="Enabled"/> is read or required. The connection string of the Redis provider is a secret and lives in
/// Infrastructure's <c>RedisOptions</c>.
/// </summary>
public sealed class CacheOptions
{
    public const string SectionName = "Cache";

    public const string RedisProvider = "Redis";

    public const string MemoryProvider = "Memory";

    public bool Enabled { get; set; }

    public string Provider { get; set; } = RedisProvider;

    public int TtlSeconds { get; set; } = 300;

    public int OperationTimeoutMilliseconds { get; set; } = 200;

    public int EpochCheckSeconds { get; set; } = 2;

    public CacheBreakerOptions Breaker { get; set; } = new();

    public TimeSpan Ttl => TimeSpan.FromSeconds(TtlSeconds);

    public TimeSpan OperationTimeout => TimeSpan.FromMilliseconds(OperationTimeoutMilliseconds);

    public bool IsRedis => string.Equals(Provider, RedisProvider, StringComparison.OrdinalIgnoreCase);
}

public sealed class CacheBreakerOptions
{
    public int FailuresBeforeOpen { get; set; } = 5;

    public int OpenSeconds { get; set; } = 15;
}

/// <summary>
/// Validates the section when the cache is on and checks nothing else while it is off. When a configuration is given, a key
/// that is present but not a whole number (an explicit empty value, which the binder would silently turn into the default)
/// is refused, naming the key. Messages name keys and never repeat a value.
/// </summary>
public sealed class CacheOptionsValidator(IConfiguration? configuration = null) : IValidateOptions<CacheOptions>
{
    private static readonly string[] IntegerKeys =
    [
        "TtlSeconds",
        "OperationTimeoutMilliseconds",
        "EpochCheckSeconds",
        "Breaker:FailuresBeforeOpen",
        "Breaker:OpenSeconds",
    ];

    public ValidateOptionsResult Validate(string? name, CacheOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.Enabled)
        {
            return ValidateOptionsResult.Success;
        }

        var failures = new List<string>();
        if (configuration is not null)
        {
            CheckRaw(key => configuration[$"{CacheOptions.SectionName}:{key}"], failures);
        }

        var section = CacheOptions.SectionName;
        if (!string.Equals(options.Provider, CacheOptions.RedisProvider, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(options.Provider, CacheOptions.MemoryProvider, StringComparison.OrdinalIgnoreCase))
        {
            failures.Add($"{section}:{nameof(CacheOptions.Provider)} must be {CacheOptions.RedisProvider} or {CacheOptions.MemoryProvider}.");
        }

        OptionRange.Check(failures, section, nameof(CacheOptions.TtlSeconds), options.TtlSeconds, 1, 86_400);
        OptionRange.Check(failures, section, nameof(CacheOptions.OperationTimeoutMilliseconds), options.OperationTimeoutMilliseconds, 10, 5000);
        OptionRange.Check(failures, section, nameof(CacheOptions.EpochCheckSeconds), options.EpochCheckSeconds, 1, 60);
        OptionRange.Check(failures, $"{section}:Breaker", nameof(CacheBreakerOptions.FailuresBeforeOpen), options.Breaker.FailuresBeforeOpen, 1, 100);
        OptionRange.Check(failures, $"{section}:Breaker", nameof(CacheBreakerOptions.OpenSeconds), options.Breaker.OpenSeconds, 1, 600);
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    /// <summary>Flags keys whose raw value is present and not a whole number. <paramref name="read"/> gets a key relative to the section.</summary>
    public static void CheckRaw(Func<string, string?> read, List<string> failures)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(failures);
        foreach (var key in IntegerKeys)
        {
            var raw = read(key);
            if (raw is not null && !int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            {
                failures.Add($"{CacheOptions.SectionName}:{key} must be a whole number.");
            }
        }
    }
}
