using Acme.Ticketing.Application.Messaging;
using Microsoft.Extensions.Configuration;
using static Acme.Ticketing.UnitTests.Application.Messaging.OptionsTestSupport;

namespace Acme.Ticketing.UnitTests.Application.Messaging;

/// <summary>Contracts/settings.md "Messaging", CB-04, FR-1230, FR-1236: nothing is read while off; every key fails naming itself.</summary>
public sealed class MessagingOptionsValidatorTests
{
    private const string Secret = "amqp://svc:s3cr3t-value@broker:5672/acme";

    public static TheoryData<string, int, int> Ranges { get; } = new()
    {
        { "Messaging:RabbitMq:Prefetch", 1, 500 },
        { "Messaging:RabbitMq:PublishTimeoutMilliseconds", 100, 60_000 },
        { "Messaging:Outbox:PollIntervalMilliseconds", 100, 60_000 },
        { "Messaging:Outbox:BatchSize", 1, 1000 },
        { "Messaging:Outbox:ClaimSeconds", 10, 600 },
        { "Messaging:Outbox:BreakerFailures", 1, 100 },
        { "Messaging:Outbox:BreakerOpenSeconds", 1, 600 },
        { "Messaging:Outbox:LagWarnSeconds", 5, 86_400 },
        { "Messaging:Outbox:RetentionDays", 1, 365 },
        { "Messaging:Consumers:MaxAttempts", 1, 20 },
        { "Messaging:Consumers:RetryBaseSeconds", 1, 3600 },
        { "Messaging:Consumers:RetryMaxSeconds", 10, 86_400 },
        { "Messaging:Consumers:ConsumedRetentionDays", 1, 365 },
        { "Messaging:Consumers:DeadRetentionDays", 1, 3650 },
    };

    private static MessagingOptionsValidator ValidatorFor(IConfiguration configuration) => new(configuration);

    private static IConfiguration On(params (string Key, string? Value)[] extra) =>
        Configuration([("Messaging:Enabled", "true"), ("Messaging:RabbitMq:ConnectionString", Secret), .. extra]);

    [Fact]
    public void While_off_nothing_else_is_read_or_required()
    {
        var configuration = Configuration(("Messaging:Enabled", "false"), ("Messaging:Outbox:BatchSize", "abc"), ("Messaging:Provider", "Nope"));
        var options = new MessagingOptions { Enabled = false, Provider = "Nope", Outbox = { BatchSize = 0 } };

        ValidatorFor(configuration).Validate(null, options).Succeeded.ShouldBeTrue();
    }

    [Fact]
    public void The_defaults_of_the_contract_are_valid_when_on()
    {
        var configuration = On();

        var options = Bind<MessagingOptions>(configuration, "Messaging");

        options.Provider.ShouldBe("RabbitMq");
        options.WorkersEnabled.ShouldBeTrue();
        options.RabbitMq.Prefetch.ShouldBe(16);
        options.RabbitMq.PublishTimeoutMilliseconds.ShouldBe(5000);
        options.Outbox.PollIntervalMilliseconds.ShouldBe(500);
        options.Outbox.BatchSize.ShouldBe(100);
        options.Outbox.ClaimSeconds.ShouldBe(60);
        options.Outbox.BreakerFailures.ShouldBe(5);
        options.Outbox.BreakerOpenSeconds.ShouldBe(15);
        options.Outbox.LagWarnSeconds.ShouldBe(60);
        options.Outbox.RetentionDays.ShouldBe(7);
        options.Consumers.MaxAttempts.ShouldBe(5);
        options.Consumers.RetryBaseSeconds.ShouldBe(10);
        options.Consumers.RetryMaxSeconds.ShouldBe(600);
        options.Consumers.ConsumedRetentionDays.ShouldBe(14);
        options.Consumers.DeadRetentionDays.ShouldBe(90);
        ValidatorFor(configuration).Validate(null, options).Succeeded.ShouldBeTrue();
    }

    [Theory]
    [MemberData(nameof(Ranges))]
    public void A_value_just_outside_its_range_fails_naming_the_full_key(string key, int min, int max)
    {
        foreach (var value in new[] { min - 1, max + 1 })
        {
            var configuration = On((key, value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            var result = ValidatorFor(configuration).Validate(null, Bind<MessagingOptions>(configuration, "Messaging"));

            result.Failed.ShouldBeTrue($"{key}={value}");
            result.Failures!.ShouldContain(f => f.Contains(key, StringComparison.Ordinal));
        }
    }

    [Theory]
    [MemberData(nameof(Ranges))]
    public void The_edges_of_the_range_are_valid(string key, int min, int max)
    {
        foreach (var value in new[] { min, max })
        {
            var configuration = On((key, value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            var result = ValidatorFor(configuration).Validate(null, Bind<MessagingOptions>(configuration, "Messaging"));

            // A range edge can break a cross-key rule (claim vs timeout) that CrossSectionRules owns, never this validator's range check.
            (result.Failures ?? []).ShouldNotContain(f => f.Contains(key, StringComparison.Ordinal) && f.Contains("between", StringComparison.Ordinal));
        }
    }

    [Theory]
    [MemberData(nameof(Ranges))]
    public void An_empty_or_non_numeric_value_fails_naming_the_key_and_never_repeating_it(string key, int min, int max)
    {
        _ = (min, max);
        foreach (var raw in new[] { string.Empty, "abc" })
        {
            var configuration = On((key, raw));
            var result = ValidatorFor(configuration).Validate(null, new MessagingOptions { Enabled = true, RabbitMq = { ConnectionString = Secret } });

            result.Failed.ShouldBeTrue();
            result.Failures!.ShouldContain(f => f.Contains(key, StringComparison.Ordinal));
            result.Failures.ShouldNotContain(f => raw.Length > 0 && f.Contains(raw, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Rabbit_mq_without_a_connection_string_fails_naming_that_key()
    {
        var result = ValidatorFor(Configuration()).Validate(null, new MessagingOptions { Enabled = true, Provider = "RabbitMq" });

        result.Failures!.ShouldContain(f => f.Contains("Messaging:RabbitMq:ConnectionString", StringComparison.Ordinal));
    }

    [Fact]
    public void The_memory_provider_needs_no_connection_string()
    {
        ValidatorFor(Configuration()).Validate(null, new MessagingOptions { Enabled = true, Provider = "Memory" }).Succeeded.ShouldBeTrue();
    }

    [Fact]
    public void An_unknown_provider_fails_naming_the_key()
    {
        var result = ValidatorFor(Configuration()).Validate(null, new MessagingOptions { Enabled = true, Provider = "Kafka", RabbitMq = { ConnectionString = Secret } });

        result.Failures!.ShouldContain(f => f.Contains("Messaging:Provider", StringComparison.Ordinal));
    }

    [Fact]
    public void The_retry_cap_below_the_base_fails_naming_both_keys()
    {
        var options = new MessagingOptions { Enabled = true, Provider = "Memory", Consumers = { RetryBaseSeconds = 100, RetryMaxSeconds = 50 } };

        var result = ValidatorFor(Configuration()).Validate(null, options);

        result.Failures!.ShouldContain(f => f.Contains("Messaging:Consumers:RetryMaxSeconds", StringComparison.Ordinal) && f.Contains("Messaging:Consumers:RetryBaseSeconds", StringComparison.Ordinal));
    }

    [Fact]
    public void A_failure_message_never_contains_the_connection_string()
    {
        var options = new MessagingOptions { Enabled = true, Provider = "Kafka", Outbox = { BatchSize = 0 }, RabbitMq = { ConnectionString = Secret, Prefetch = 0 } };

        var result = ValidatorFor(Configuration(("Messaging:RabbitMq:ConnectionString", Secret))).Validate(null, options);

        result.Failed.ShouldBeTrue();
        string.Join('\n', result.Failures!).ShouldNotContain("s3cr3t-value");
        string.Join('\n', result.Failures!).ShouldNotContain("broker");
    }
}
