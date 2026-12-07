using System.Globalization;
using Acme.Ticketing.Application.Notifications;
using Microsoft.Extensions.Configuration;
using static Acme.Ticketing.UnitTests.Application.Messaging.OptionsTestSupport;

namespace Acme.Ticketing.UnitTests.Application.Notifications;

/// <summary>Contracts/settings.md "Notifications", CB-04, FR-1236: nothing checked while off; every key named; the SMTP password never repeated.</summary>
public sealed class NotificationOptionsValidatorTests
{
    private const string Password = "smtp-pass-7731";

    public static TheoryData<string, int, int> Ranges { get; } = new()
    {
        { "Notifications:MaxAttempts", 1, 20 },
        { "Notifications:RetryBaseSeconds", 1, 3600 },
        { "Notifications:RetryMaxSeconds", 30, 86_400 },
        { "Notifications:MessageTtlHours", 1, 168 },
        { "Notifications:PollIntervalMilliseconds", 100, 60_000 },
        { "Notifications:DispatchBatchSize", 1, 500 },
        { "Notifications:Concurrency", 1, 64 },
        { "Notifications:ClaimSeconds", 31, 900 },
        { "Notifications:SendTimeoutSeconds", 1, 120 },
        { "Notifications:BreakerFailures", 1, 100 },
        { "Notifications:BreakerOpenSeconds", 1, 600 },
        { "Notifications:DailyCapPerOrganizer", 1, 1_000_000 },
        { "Notifications:MaxTicketsListed", 1, 200 },
        { "Notifications:RecordRetentionDays", 1, 365 },
        { "Notifications:TestMessagesPerMinute", 1, 60 },
        { "Notifications:Email:Smtp:Port", 1, 65_535 },
    };

    private static IConfiguration On(params (string Key, string? Value)[] extra) =>
        Configuration(
        [
            ("Notifications:Enabled", "true"),
            ("Notifications:Email:FromAddress", "tickets@acme.example"),
            ("Notifications:Email:Smtp:Host", "smtp.acme.example"),
            ("Notifications:Email:Smtp:Security", "StartTls"),
            .. extra,
        ]);

    private static NotificationOptionsValidator Validator(IConfiguration configuration, bool development = false) => new(configuration, development);

    private static Microsoft.Extensions.Options.ValidateOptionsResult Validate(IConfiguration configuration, bool development = false) =>
        Validator(configuration, development).Validate(null, Bind<NotificationOptions>(configuration, "Notifications"));

    [Fact]
    public void While_off_nothing_is_checked()
    {
        var options = new NotificationOptions { Enabled = false, MaxAttempts = 0, DefaultLanguage = "xx" };
        options.Email.FromAddress = "not an address";

        Validator(Configuration(("Notifications:MaxAttempts", "abc"))).Validate(null, options).Succeeded.ShouldBeTrue();
    }

    [Fact]
    public void The_defaults_of_the_contract_are_valid_when_on()
    {
        var configuration = On();

        var options = Bind<NotificationOptions>(configuration, "Notifications");

        options.TemplatesPath.ShouldBe("templates");
        options.DefaultLanguage.ShouldBe("en");
        options.MaxAttempts.ShouldBe(6);
        options.RetryBaseSeconds.ShouldBe(30);
        options.RetryMaxSeconds.ShouldBe(3600);
        options.MessageTtlHours.ShouldBe(24);
        options.PollIntervalMilliseconds.ShouldBe(1000);
        options.DispatchBatchSize.ShouldBe(50);
        options.Concurrency.ShouldBe(8);
        options.ClaimSeconds.ShouldBe(120);
        options.SendTimeoutSeconds.ShouldBe(30);
        options.BreakerFailures.ShouldBe(5);
        options.BreakerOpenSeconds.ShouldBe(30);
        options.DailyCapPerOrganizer.ShouldBe(1000);
        options.MaxTicketsListed.ShouldBe(20);
        options.RecordRetentionDays.ShouldBe(30);
        options.TestMessagesPerMinute.ShouldBe(5);
        options.Email.Provider.ShouldBe("Smtp");
        options.Email.Smtp.Port.ShouldBe(587);
        options.Email.Smtp.Security.ShouldBe("StartTls");
        options.Sms.Provider.ShouldBe("Recording");
        Validate(configuration).Succeeded.ShouldBeTrue();
    }

    [Theory]
    [MemberData(nameof(Ranges))]
    public void A_value_just_outside_its_range_fails_naming_the_full_key(string key, int min, int max)
    {
        foreach (var value in new[] { min - 1, max + 1 })
        {
            var configuration = On((key, value.ToString(CultureInfo.InvariantCulture)));

            var result = Validate(configuration);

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
            var result = Validator(On((key, raw))).Validate(null, new NotificationOptions { Enabled = true });

            result.Failed.ShouldBeTrue();
            result.Failures!.ShouldContain(f => f.Contains(key, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void The_claim_period_must_exceed_the_send_timeout()
    {
        var configuration = On(("Notifications:ClaimSeconds", "30"), ("Notifications:SendTimeoutSeconds", "30"));

        var result = Validate(configuration);

        result.Failures!.ShouldContain(f => f.Contains("Notifications:ClaimSeconds", StringComparison.Ordinal) && f.Contains("Notifications:SendTimeoutSeconds", StringComparison.Ordinal));
    }

    [Fact]
    public void The_retry_cap_below_the_base_fails_naming_both_keys()
    {
        var result = Validate(On(("Notifications:RetryBaseSeconds", "100"), ("Notifications:RetryMaxSeconds", "99")));

        result.Failures!.ShouldContain(f => f.Contains("Notifications:RetryMaxSeconds", StringComparison.Ordinal) && f.Contains("Notifications:RetryBaseSeconds", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-an-address")]
    [InlineData("two@@acme.example")]
    [InlineData("Name <a@acme.example>")]
    public void A_missing_or_invalid_from_address_fails_naming_the_key(string? from)
    {
        var result = Validate(On(("Notifications:Email:FromAddress", from)));

        result.Failures!.ShouldContain(f => f.Contains("Notifications:Email:FromAddress", StringComparison.Ordinal));
    }

    [Fact]
    public void Smtp_without_a_host_fails_naming_the_key()
    {
        var result = Validate(On(("Notifications:Email:Smtp:Host", null)));

        result.Failures!.ShouldContain(f => f.Contains("Notifications:Email:Smtp:Host", StringComparison.Ordinal));
    }

    [Fact]
    public void The_recording_email_provider_needs_no_host()
    {
        var result = Validate(On(("Notifications:Email:Provider", "Recording"), ("Notifications:Email:Smtp:Host", null)));

        result.Succeeded.ShouldBeTrue();
    }

    [Fact]
    public void An_unknown_email_or_sms_provider_fails_naming_the_key()
    {
        var result = Validate(On(("Notifications:Email:Provider", "Pigeon"), ("Notifications:Sms:Provider", "Smoke")));

        result.Failures!.ShouldContain(f => f.Contains("Notifications:Email:Provider", StringComparison.Ordinal));
        result.Failures!.ShouldContain(f => f.Contains("Notifications:Sms:Provider", StringComparison.Ordinal));
    }

    [Fact]
    public void A_username_without_a_password_fails_naming_the_password_key_and_not_a_value()
    {
        var result = Validate(On(("Notifications:Email:Smtp:Username", "mailer")));

        result.Failures!.ShouldContain(f => f.Contains("Notifications:Email:Smtp:Password", StringComparison.Ordinal));
    }

    [Fact]
    public void A_username_with_a_password_is_valid() =>
        Validate(On(("Notifications:Email:Smtp:Username", "mailer"), ("Notifications:Email:Smtp:Password", Password))).Succeeded.ShouldBeTrue();

    [Fact]
    public void Security_none_is_refused_outside_development_and_allowed_in_it()
    {
        var configuration = On(("Notifications:Email:Smtp:Security", "None"));

        Validate(configuration).Failures!.ShouldContain(f => f.Contains("Notifications:Email:Smtp:Security", StringComparison.Ordinal));
        Validate(configuration, development: true).Succeeded.ShouldBeTrue();
    }

    [Fact]
    public void An_unknown_security_mode_fails_naming_the_key()
    {
        Validate(On(("Notifications:Email:Smtp:Security", "Maybe"))).Failures!.ShouldContain(f => f.Contains("Notifications:Email:Smtp:Security", StringComparison.Ordinal));
    }

    [Fact]
    public void Sns_without_a_region_fails_naming_the_key_and_with_one_is_valid()
    {
        Validate(On(("Notifications:Sms:Provider", "Sns"))).Failures!.ShouldContain(f => f.Contains("Notifications:Sms:Sns:Region", StringComparison.Ordinal));
        Validate(On(("Notifications:Sms:Provider", "Sns"), ("Notifications:Sms:Sns:Region", "ap-southeast-1"))).Succeeded.ShouldBeTrue();
    }

    [Fact]
    public void A_default_language_that_is_not_shipped_fails_naming_the_key()
    {
        Validate(On(("Notifications:DefaultLanguage", "xx"))).Failures!.ShouldContain(f => f.Contains("Notifications:DefaultLanguage", StringComparison.Ordinal));
    }

    [Fact]
    public void No_message_contains_the_smtp_password()
    {
        var configuration = On(
            ("Notifications:Email:Smtp:Username", "mailer"),
            ("Notifications:Email:Smtp:Password", Password),
            ("Notifications:Email:Smtp:Security", "None"),
            ("Notifications:Email:FromAddress", "bad"),
            ("Notifications:MaxAttempts", "0"));

        var result = Validate(configuration);

        result.Failed.ShouldBeTrue();
        string.Join('\n', result.Failures!).ShouldNotContain(Password);
    }
}
