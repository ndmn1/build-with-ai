using Acme.Ticketing.Application.Orders;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Application.Jobs;

/// <summary>
/// Settings section <c>Jobs</c> (research R77, <c>contracts/jobs-settings.md</c>, CB-04). The cross-setting rule
/// <c>LeaseSeconds</c> &gt; 2 × <c>Payments:TimeoutSeconds</c> + 10 is checked by the Api's timeout order validator.
/// </summary>
public sealed class JobsOptions
{
    public const string SectionName = "Jobs";

    public const string OrderExpiryName = "order-expiry";

    public const string PaymentSettlementName = "payment-settlement";

    public const string IdempotencyPurgeName = "idempotency-purge";

    /// <summary>The purge of outbox, consumed, dead-event and notification records (feature 012 research R120); exists only while <c>Messaging:Enabled</c>.</summary>
    public const string MessagingPurgeName = "messaging-purge";

    /// <summary>The master switch: false means this copy runs only the API (FR-419).</summary>
    public bool Enabled { get; set; } = true;

    public int LeaseSeconds { get; set; } = 120;

    public int RunRetryLimit { get; set; } = 3;

    public int RunRetryBaseSeconds { get; set; } = 2;

    public int ItemBackoffBaseSeconds { get; set; } = 60;

    public int ItemBackoffMaxSeconds { get; set; } = 3600;

    public int ItemFailuresBeforeAlert { get; set; } = 5;

    public int RunFailuresBeforeAlert { get; set; } = 5;

    /// <summary>Order times are measured this much behind the clock, so a fast clock never expires an order early (R75).</summary>
    public int ClockSkewToleranceSeconds { get; set; } = 5;

    public JobOptions OrderExpiry { get; set; } = new() { IntervalSeconds = 60, BatchSize = 200 };

    public JobOptions PaymentSettlement { get; set; } = new() { IntervalSeconds = 60, BatchSize = 200 };

    public JobOptions IdempotencyPurge { get; set; } = new() { IntervalSeconds = 900, BatchSize = 5000 };

    public JobOptions MessagingPurge { get; set; } = new() { IntervalSeconds = 900, BatchSize = 5000 };

    public TimeSpan Skew => TimeSpan.FromSeconds(ClockSkewToleranceSeconds);
}

public sealed class JobsOptionsValidator : IValidateOptions<JobsOptions>
{
    private const string Section = JobsOptions.SectionName;

    public ValidateOptionsResult Validate(string? name, JobsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();
        OptionRange.Check(failures, Section, nameof(JobsOptions.LeaseSeconds), options.LeaseSeconds, 10, 3600);
        OptionRange.Check(failures, Section, nameof(JobsOptions.RunRetryLimit), options.RunRetryLimit, 0, 10);
        OptionRange.Check(failures, Section, nameof(JobsOptions.RunRetryBaseSeconds), options.RunRetryBaseSeconds, 1, 60);
        OptionRange.Check(failures, Section, nameof(JobsOptions.ItemBackoffBaseSeconds), options.ItemBackoffBaseSeconds, 1, 3600);
        if (options.ItemBackoffMaxSeconds < options.ItemBackoffBaseSeconds)
        {
            failures.Add($"{Section}:{nameof(JobsOptions.ItemBackoffMaxSeconds)} must be at least {Section}:{nameof(JobsOptions.ItemBackoffBaseSeconds)} ({options.ItemBackoffBaseSeconds}).");
        }
        else
        {
            OptionRange.Check(failures, Section, nameof(JobsOptions.ItemBackoffMaxSeconds), options.ItemBackoffMaxSeconds, 1, 86_400);
        }

        OptionRange.Check(failures, Section, nameof(JobsOptions.ItemFailuresBeforeAlert), options.ItemFailuresBeforeAlert, 1, 100);
        OptionRange.Check(failures, Section, nameof(JobsOptions.RunFailuresBeforeAlert), options.RunFailuresBeforeAlert, 1, 100);
        OptionRange.Check(failures, Section, nameof(JobsOptions.ClockSkewToleranceSeconds), options.ClockSkewToleranceSeconds, 0, 60);
        CheckJob(failures, "OrderExpiry", options.OrderExpiry, 5000);
        CheckJob(failures, "PaymentSettlement", options.PaymentSettlement, 5000);
        CheckJob(failures, "IdempotencyPurge", options.IdempotencyPurge, 100_000);
        CheckJob(failures, "MessagingPurge", options.MessagingPurge, 100_000);
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static void CheckJob(List<string> failures, string job, JobOptions options, int maxBatch)
    {
        var section = $"{Section}:{job}";
        OptionRange.Check(failures, section, nameof(JobOptions.IntervalSeconds), options.IntervalSeconds, JobOptions.MinIntervalSeconds, JobOptions.MaxIntervalSeconds);
        OptionRange.Check(failures, section, nameof(JobOptions.BatchSize), options.BatchSize, 1, maxBatch);
    }
}
