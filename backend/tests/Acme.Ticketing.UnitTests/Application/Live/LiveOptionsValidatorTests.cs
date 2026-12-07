using System.Globalization;
using Acme.Ticketing.Application.Live;
using Microsoft.Extensions.Configuration;
using static Acme.Ticketing.UnitTests.Application.Messaging.OptionsTestSupport;

namespace Acme.Ticketing.UnitTests.Application.Live;

/// <summary>Contracts/settings.md "Live", CB-04, FR-1236.</summary>
public sealed class LiveOptionsValidatorTests
{
    private const string Secret = "redis-secret-4417";

    public static TheoryData<string, int, int> Ranges { get; } = new()
    {
        { "Live:MaxConnectionsPerUser", 1, 100 },
        { "Live:MaxConnectionsPerOrganizer", 5, 10_000 },
        { "Live:MaxUpdateBytes", 256, 65_536 },
        { "Live:MaxUpdatesPerSecondPerSubscriber", 1, 50 },
        { "Live:SendTimeoutMilliseconds", 100, 60_000 },
        { "Live:KeepAliveSeconds", 1, 120 },
        { "Live:ClientTimeoutSeconds", 30, 600 },
        { "Live:BufferBytes", 4096, 1_048_576 },
    };

    private static IConfiguration On(params (string Key, string? Value)[] extra) => Configuration([("Live:Enabled", "true"), .. extra]);

    private static Microsoft.Extensions.Options.ValidateOptionsResult Validate(IConfiguration configuration) =>
        new LiveOptionsValidator(configuration).Validate(null, Bind<LiveOptions>(configuration, "Live"));

    [Fact]
    public void While_off_nothing_is_checked()
    {
        var options = new LiveOptions { Enabled = false, MaxConnectionsPerUser = 0, Backplane = { Provider = "Nope" } };

        new LiveOptionsValidator(Configuration(("Live:BufferBytes", "abc"))).Validate(null, options).Succeeded.ShouldBeTrue();
    }

    [Fact]
    public void The_defaults_of_the_contract_are_valid_when_on()
    {
        var configuration = On();

        var options = Bind<LiveOptions>(configuration, "Live");

        options.Backplane.Provider.ShouldBe("None");
        options.AllowQueryStringToken.ShouldBeFalse();
        options.MaxConnectionsPerUser.ShouldBe(5);
        options.MaxConnectionsPerOrganizer.ShouldBe(200);
        options.MaxUpdateBytes.ShouldBe(4096);
        options.MaxUpdatesPerSecondPerSubscriber.ShouldBe(4);
        options.SendTimeoutMilliseconds.ShouldBe(2000);
        options.KeepAliveSeconds.ShouldBe(15);
        options.ClientTimeoutSeconds.ShouldBe(45);
        options.BufferBytes.ShouldBe(65_536);
        Validate(configuration).Succeeded.ShouldBeTrue();
    }

    [Theory]
    [MemberData(nameof(Ranges))]
    public void A_value_just_outside_its_range_fails_naming_the_full_key(string key, int min, int max)
    {
        foreach (var value in new[] { min - 1, max + 1 })
        {
            var result = Validate(On((key, value.ToString(CultureInfo.InvariantCulture))));

            result.Failed.ShouldBeTrue($"{key}={value}");
            result.Failures!.ShouldContain(f => f.Contains(key, StringComparison.Ordinal));
        }
    }

    [Theory]
    [MemberData(nameof(Ranges))]
    public void An_empty_or_non_numeric_value_fails_naming_the_key(string key, int min, int max)
    {
        _ = (min, max);
        foreach (var raw in new[] { string.Empty, "abc" })
        {
            var result = new LiveOptionsValidator(On((key, raw))).Validate(null, new LiveOptions { Enabled = true });

            result.Failures!.ShouldContain(f => f.Contains(key, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void The_organizer_limit_below_the_user_limit_fails_naming_both_keys()
    {
        var result = Validate(On(("Live:MaxConnectionsPerUser", "10"), ("Live:MaxConnectionsPerOrganizer", "9")));

        result.Failures!.ShouldContain(f => f.Contains("Live:MaxConnectionsPerOrganizer", StringComparison.Ordinal) && f.Contains("Live:MaxConnectionsPerUser", StringComparison.Ordinal));
    }

    [Fact]
    public void The_client_timeout_below_twice_the_keep_alive_fails_naming_both_keys()
    {
        var result = Validate(On(("Live:KeepAliveSeconds", "20"), ("Live:ClientTimeoutSeconds", "39")));

        result.Failures!.ShouldContain(f => f.Contains("Live:ClientTimeoutSeconds", StringComparison.Ordinal) && f.Contains("Live:KeepAliveSeconds", StringComparison.Ordinal));
        Validate(On(("Live:KeepAliveSeconds", "20"), ("Live:ClientTimeoutSeconds", "40"))).Succeeded.ShouldBeTrue();
    }

    [Fact]
    public void The_redis_backplane_without_a_connection_string_fails_naming_the_key()
    {
        var result = Validate(On(("Live:Backplane:Provider", "Redis")));

        result.Failures!.ShouldContain(f => f.Contains("Live:Backplane:ConnectionString", StringComparison.Ordinal));
        Validate(On(("Live:Backplane:Provider", "Redis"), ("Live:Backplane:ConnectionString", Secret))).Succeeded.ShouldBeTrue();
    }

    [Fact]
    public void An_unknown_backplane_provider_fails_naming_the_key() =>
        Validate(On(("Live:Backplane:Provider", "Kafka"))).Failures!.ShouldContain(f => f.Contains("Live:Backplane:Provider", StringComparison.Ordinal));

    [Fact]
    public void No_message_contains_the_connection_string()
    {
        var result = Validate(On(("Live:Backplane:Provider", "Kafka"), ("Live:Backplane:ConnectionString", Secret), ("Live:BufferBytes", "1")));

        result.Failed.ShouldBeTrue();
        string.Join('\n', result.Failures!).ShouldNotContain(Secret);
    }
}
