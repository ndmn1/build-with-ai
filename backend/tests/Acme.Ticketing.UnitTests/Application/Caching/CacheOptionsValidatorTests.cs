using Acme.Ticketing.Application.Caching;

namespace Acme.Ticketing.UnitTests.Application.Caching;

/// <summary>Research R106, contracts/settings.md, CB-04: nothing is read while the cache is off, and each setting fails just outside its range naming its full key.</summary>
public sealed class CacheOptionsValidatorTests
{
    private readonly CacheOptionsValidator _validator = new();

    [Fact]
    public void While_off_nothing_else_is_checked()
    {
        var result = _validator.Validate(null, new CacheOptions { Enabled = false, Provider = "Postgres", TtlSeconds = 0, OperationTimeoutMilliseconds = -1 });

        result.Succeeded.ShouldBeTrue();
    }

    [Fact]
    public void The_defaults_are_valid_when_on() =>
        _validator.Validate(null, new CacheOptions { Enabled = true }).Succeeded.ShouldBeTrue();

    [Theory]
    [InlineData("Cache:TtlSeconds", 0)]
    [InlineData("Cache:TtlSeconds", 86_401)]
    [InlineData("Cache:OperationTimeoutMilliseconds", 9)]
    [InlineData("Cache:OperationTimeoutMilliseconds", 5001)]
    [InlineData("Cache:EpochCheckSeconds", 0)]
    [InlineData("Cache:EpochCheckSeconds", 61)]
    [InlineData("Cache:Breaker:FailuresBeforeOpen", 0)]
    [InlineData("Cache:Breaker:FailuresBeforeOpen", 101)]
    [InlineData("Cache:Breaker:OpenSeconds", 0)]
    [InlineData("Cache:Breaker:OpenSeconds", 601)]
    public void A_value_just_outside_its_range_fails_naming_the_full_key(string key, int value)
    {
        var options = new CacheOptions { Enabled = true };
        switch (key)
        {
            case "Cache:TtlSeconds":
                options.TtlSeconds = value;
                break;
            case "Cache:OperationTimeoutMilliseconds":
                options.OperationTimeoutMilliseconds = value;
                break;
            case "Cache:EpochCheckSeconds":
                options.EpochCheckSeconds = value;
                break;
            case "Cache:Breaker:FailuresBeforeOpen":
                options.Breaker.FailuresBeforeOpen = value;
                break;
            default:
                options.Breaker.OpenSeconds = value;
                break;
        }

        var result = _validator.Validate(null, options);

        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldContain(key);
    }

    [Theory]
    [InlineData("Cache:TtlSeconds", 1)]
    [InlineData("Cache:TtlSeconds", 86_400)]
    [InlineData("Cache:OperationTimeoutMilliseconds", 10)]
    [InlineData("Cache:OperationTimeoutMilliseconds", 5000)]
    [InlineData("Cache:EpochCheckSeconds", 1)]
    [InlineData("Cache:EpochCheckSeconds", 60)]
    [InlineData("Cache:Breaker:FailuresBeforeOpen", 1)]
    [InlineData("Cache:Breaker:FailuresBeforeOpen", 100)]
    [InlineData("Cache:Breaker:OpenSeconds", 1)]
    [InlineData("Cache:Breaker:OpenSeconds", 600)]
    public void A_value_on_the_edge_of_its_range_is_valid(string key, int value)
    {
        var options = new CacheOptions { Enabled = true };
        switch (key)
        {
            case "Cache:TtlSeconds":
                options.TtlSeconds = value;
                break;
            case "Cache:OperationTimeoutMilliseconds":
                options.OperationTimeoutMilliseconds = value;
                break;
            case "Cache:EpochCheckSeconds":
                options.EpochCheckSeconds = value;
                break;
            case "Cache:Breaker:FailuresBeforeOpen":
                options.Breaker.FailuresBeforeOpen = value;
                break;
            default:
                options.Breaker.OpenSeconds = value;
                break;
        }

        _validator.Validate(null, options).Succeeded.ShouldBeTrue();
    }

    [Theory]
    [InlineData("Postgres")]
    [InlineData("")]
    public void An_unknown_provider_names_the_provider_key(string provider)
    {
        var result = _validator.Validate(null, new CacheOptions { Enabled = true, Provider = provider });

        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldContain("Cache:Provider");
    }

    [Theory]
    [InlineData("Redis")]
    [InlineData("Memory")]
    [InlineData("memory")]
    public void Both_providers_are_valid(string provider) =>
        _validator.Validate(null, new CacheOptions { Enabled = true, Provider = provider }).Succeeded.ShouldBeTrue();

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("1.5")]
    public void A_raw_value_that_is_not_a_whole_number_is_named_and_never_repeated(string raw)
    {
        var failures = new List<string>();

        CacheOptionsValidator.CheckRaw(key => key == "TtlSeconds" ? raw : null, failures);

        failures.ShouldHaveSingleItem().ShouldContain("Cache:TtlSeconds");
        failures[0].ShouldNotContain("abc");
    }

    [Fact]
    public void Absent_raw_values_are_fine()
    {
        var failures = new List<string>();

        CacheOptionsValidator.CheckRaw(_ => null, failures);

        failures.ShouldBeEmpty();
    }
}
