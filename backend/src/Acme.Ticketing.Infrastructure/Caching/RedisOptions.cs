using Acme.Ticketing.Application.Caching;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Acme.Ticketing.Infrastructure.Caching;

/// <summary>
/// <c>Cache:Redis</c>. The connection string is a secret (SEC-04, FR-1118): user secrets or <c>.env</c> locally, a secret store
/// when deployed. Required and parseable only when the cache is on with the Redis provider.
/// </summary>
public sealed class RedisOptions
{
    public const string SectionName = "Cache:Redis";

    public const string ConnectionStringKey = "Cache:Redis:ConnectionString";

    public string? ConnectionString { get; set; }
}

public sealed class RedisOptionsValidator(IOptions<CacheOptions> cache) : IValidateOptions<RedisOptions>
{
    public ValidateOptionsResult Validate(string? name, RedisOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!cache.Value.Enabled || !cache.Value.IsRedis)
        {
            return ValidateOptionsResult.Success;
        }

        if (string.IsNullOrWhiteSpace(options.ConnectionString))
        {
            return ValidateOptionsResult.Fail($"{RedisOptions.ConnectionStringKey} is required when the cache is enabled with the {CacheOptions.RedisProvider} provider.");
        }

        try
        {
            _ = ConfigurationOptions.Parse(options.ConnectionString);
        }
        catch (Exception)
        {
            // the value is never repeated: a connection string holds the password
            return ValidateOptionsResult.Fail($"{RedisOptions.ConnectionStringKey} is not a valid Redis connection string.");
        }

        return ValidateOptionsResult.Success;
    }
}
