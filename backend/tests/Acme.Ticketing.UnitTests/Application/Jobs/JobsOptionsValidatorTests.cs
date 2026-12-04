using Acme.Ticketing.Application.Jobs;

namespace Acme.Ticketing.UnitTests.Application.Jobs;

/// <summary>Research R77, <c>contracts/jobs-settings.md</c>: every range names the full key (T005, CB-04).</summary>
public sealed class JobsOptionsValidatorTests
{
    private static readonly JobsOptionsValidator Validator = new();

    [Fact]
    public void The_defaults_are_valid_and_match_the_documented_values()
    {
        var options = new JobsOptions();

        Validator.Validate(null, options).Succeeded.ShouldBeTrue();
        options.Enabled.ShouldBeTrue();
        options.LeaseSeconds.ShouldBe(120);
        options.RunRetryLimit.ShouldBe(3);
        options.RunRetryBaseSeconds.ShouldBe(2);
        options.ItemBackoffBaseSeconds.ShouldBe(60);
        options.ItemBackoffMaxSeconds.ShouldBe(3600);
        options.ItemFailuresBeforeAlert.ShouldBe(5);
        options.RunFailuresBeforeAlert.ShouldBe(5);
        options.ClockSkewToleranceSeconds.ShouldBe(5);
        options.OrderExpiry.ShouldSatisfyAllConditions(
            o => o.Enabled.ShouldBeTrue(),
            o => o.IntervalSeconds.ShouldBe(60),
            o => o.BatchSize.ShouldBe(200));
        options.PaymentSettlement.IntervalSeconds.ShouldBe(60);
        options.IdempotencyPurge.ShouldSatisfyAllConditions(
            o => o.IntervalSeconds.ShouldBe(900),
            o => o.BatchSize.ShouldBe(5000));
    }

    public static TheoryData<string, Action<JobsOptions>> Invalid => new()
    {
        { "Jobs:LeaseSeconds must be between 10 and 3600.", o => o.LeaseSeconds = 9 },
        { "Jobs:LeaseSeconds must be between 10 and 3600.", o => o.LeaseSeconds = 3601 },
        { "Jobs:RunRetryLimit must be between 0 and 10.", o => o.RunRetryLimit = -1 },
        { "Jobs:RunRetryLimit must be between 0 and 10.", o => o.RunRetryLimit = 11 },
        { "Jobs:RunRetryBaseSeconds must be between 1 and 60.", o => o.RunRetryBaseSeconds = 0 },
        { "Jobs:RunRetryBaseSeconds must be between 1 and 60.", o => o.RunRetryBaseSeconds = 61 },
        { "Jobs:ItemBackoffBaseSeconds must be between 1 and 3600.", o => o.ItemBackoffBaseSeconds = 0 },
        { "Jobs:ItemBackoffBaseSeconds must be between 1 and 3600.", o => o.ItemBackoffBaseSeconds = 3601 },
        { "Jobs:ItemBackoffMaxSeconds must be between 1 and 86400.", o => o.ItemBackoffMaxSeconds = 86_401 },
        { "Jobs:ItemFailuresBeforeAlert must be between 1 and 100.", o => o.ItemFailuresBeforeAlert = 0 },
        { "Jobs:ItemFailuresBeforeAlert must be between 1 and 100.", o => o.ItemFailuresBeforeAlert = 101 },
        { "Jobs:RunFailuresBeforeAlert must be between 1 and 100.", o => o.RunFailuresBeforeAlert = 0 },
        { "Jobs:RunFailuresBeforeAlert must be between 1 and 100.", o => o.RunFailuresBeforeAlert = 101 },
        { "Jobs:ClockSkewToleranceSeconds must be between 0 and 60.", o => o.ClockSkewToleranceSeconds = -1 },
        { "Jobs:ClockSkewToleranceSeconds must be between 0 and 60.", o => o.ClockSkewToleranceSeconds = 61 },
        { "Jobs:OrderExpiry:IntervalSeconds must be between 5 and 86400.", o => o.OrderExpiry.IntervalSeconds = 4 },
        { "Jobs:OrderExpiry:IntervalSeconds must be between 5 and 86400.", o => o.OrderExpiry.IntervalSeconds = 86_401 },
        { "Jobs:OrderExpiry:BatchSize must be between 1 and 5000.", o => o.OrderExpiry.BatchSize = 0 },
        { "Jobs:OrderExpiry:BatchSize must be between 1 and 5000.", o => o.OrderExpiry.BatchSize = 5001 },
        { "Jobs:PaymentSettlement:IntervalSeconds must be between 5 and 86400.", o => o.PaymentSettlement.IntervalSeconds = 1 },
        { "Jobs:PaymentSettlement:BatchSize must be between 1 and 5000.", o => o.PaymentSettlement.BatchSize = 5001 },
        { "Jobs:IdempotencyPurge:IntervalSeconds must be between 5 and 86400.", o => o.IdempotencyPurge.IntervalSeconds = 86_401 },
        { "Jobs:IdempotencyPurge:BatchSize must be between 1 and 100000.", o => o.IdempotencyPurge.BatchSize = 0 },
        { "Jobs:IdempotencyPurge:BatchSize must be between 1 and 100000.", o => o.IdempotencyPurge.BatchSize = 100_001 },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public void A_value_just_outside_its_range_fails_naming_the_full_key(string expected, Action<JobsOptions> change)
    {
        var options = new JobsOptions();
        change(options);

        var result = Validator.Validate(null, options);

        result.Failed.ShouldBeTrue();
        result.Failures!.ShouldContain(expected);
    }

    [Fact]
    public void The_backoff_cap_below_the_base_fails_naming_both_keys()
    {
        var options = new JobsOptions { ItemBackoffBaseSeconds = 60, ItemBackoffMaxSeconds = 59 };

        var result = Validator.Validate(null, options);

        result.Failures!.ShouldContain("Jobs:ItemBackoffMaxSeconds must be at least Jobs:ItemBackoffBaseSeconds (60).");
    }

    [Fact]
    public void The_boundary_values_are_valid()
    {
        var options = new JobsOptions
        {
            LeaseSeconds = 10,
            RunRetryLimit = 0,
            RunRetryBaseSeconds = 60,
            ItemBackoffBaseSeconds = 3600,
            ItemBackoffMaxSeconds = 86_400,
            ItemFailuresBeforeAlert = 100,
            RunFailuresBeforeAlert = 1,
            ClockSkewToleranceSeconds = 0,
            OrderExpiry = { IntervalSeconds = 5, BatchSize = 5000 },
            IdempotencyPurge = { IntervalSeconds = 86_400, BatchSize = 100_000 },
        };

        Validator.Validate(null, options).Succeeded.ShouldBeTrue();
    }

    [Fact]
    public void Several_failures_are_all_reported()
    {
        var options = new JobsOptions { LeaseSeconds = 1, RunRetryLimit = 99 };

        Validator.Validate(null, options).Failures!.Count().ShouldBe(2);
    }
}
