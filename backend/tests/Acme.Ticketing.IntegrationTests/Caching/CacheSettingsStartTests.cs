using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.IntegrationTests.Caching;

/// <summary>FR-1118, FR-1119: invalid cache settings stop the start and name the key, never the value; the cache off needs none of them.</summary>
public sealed class CacheSettingsStartTests
{
    [Theory]
    [InlineData("Cache:TtlSeconds", "0", "Cache:TtlSeconds")]
    [InlineData("Cache:TtlSeconds", "abc", "Cache:TtlSeconds")]
    [InlineData("Cache:OperationTimeoutMilliseconds", "5", "Cache:OperationTimeoutMilliseconds")]
    [InlineData("Cache:EpochCheckSeconds", "0", "Cache:EpochCheckSeconds")]
    [InlineData("Cache:Breaker:FailuresBeforeOpen", "0", "FailuresBeforeOpen")]
    [InlineData("Cache:Breaker:OpenSeconds", "0", "OpenSeconds")]
    [InlineData("Cache:Provider", "Memcached", "Cache:Provider")]
    public void An_invalid_setting_stops_the_start_and_names_the_key(string key, string value, string expected)
    {
        var failure = StartupFailure(new Dictionary<string, string?> { ["Cache:Enabled"] = "true", ["Cache:Provider"] = "Memory", [key] = value });

        failure.Message.ShouldContain(expected);
    }

    [Fact]
    public void A_missing_redis_connection_string_stops_the_start_and_names_the_key()
    {
        var failure = StartupFailure(new Dictionary<string, string?> { ["Cache:Enabled"] = "true", ["Cache:Provider"] = "Redis", ["Cache:Redis:ConnectionString"] = "" });

        failure.Message.ShouldContain("Cache:Redis:ConnectionString");
    }

    [Fact]
    public void An_unparseable_redis_connection_string_is_refused_without_repeating_it()
    {
        const string secret = "host=x,password=Zyzzyva-Hunter2,,,=";
        var failure = StartupFailure(new Dictionary<string, string?> { ["Cache:Enabled"] = "true", ["Cache:Provider"] = "Redis", ["Cache:Redis:ConnectionString"] = secret });

        failure.Message.ShouldContain("Cache:Redis:ConnectionString");
        failure.Message.ShouldNotContain("Zyzzyva-Hunter2");
    }

    [Fact]
    public void With_the_cache_off_no_cache_setting_is_needed_and_the_service_starts()
    {
        using var factory = new ApiFactory(new ApiFactoryOptions
        {
            Settings = new Dictionary<string, string?> { ["Cache:Enabled"] = "false", ["Cache:Redis:ConnectionString"] = "" },
        });

        factory.CreateClient().Dispose();
    }

    private static Exception StartupFailure(Dictionary<string, string?> settings)
    {
        using var factory = new ApiFactory(new ApiFactoryOptions { Settings = settings });
        var exception = Should.Throw<Exception>(() => factory.CreateClient());
        return Flatten(exception).FirstOrDefault(e => e is OptionsValidationException || (e is InvalidOperationException && e.Message.StartsWith("Failed to convert configuration value", StringComparison.Ordinal)))
            ?? throw new ShouldAssertException($"Expected a settings validation failure but got: {exception}");
    }

    private static IEnumerable<Exception> Flatten(Exception exception)
    {
        yield return exception;
        var inner = exception is AggregateException aggregate ? aggregate.InnerExceptions : [exception.InnerException!];
        foreach (var child in inner.Where(e => e is not null))
        {
            foreach (var nested in Flatten(child))
            {
                yield return nested;
            }
        }
    }
}
