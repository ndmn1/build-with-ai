using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Application.Orders;

/// <summary>
/// Settings section <c>Idempotency</c> (data-model.md "Configuration", API-10, research R57). The cross-section rule
/// <c>LeaseSeconds</c> &gt; <c>RequestLimits:TimeoutSeconds</c> + 2 × <c>Payments:TimeoutSeconds</c> is checked by the Api's
/// timeout order validator.
/// </summary>
public sealed class IdempotencyOptions
{
    public const string SectionName = "Idempotency";

    /// <summary>How long a completed request is replayed, and how long an order is found by its key.</summary>
    public int RetentionHours { get; set; } = 24;

    /// <summary>How long a claim stays in progress before another request may take it over.</summary>
    public int LeaseSeconds { get; set; } = 120;
}

public sealed class IdempotencyOptionsValidator : IValidateOptions<IdempotencyOptions>
{
    public ValidateOptionsResult Validate(string? name, IdempotencyOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();
        OptionRange.Check(failures, IdempotencyOptions.SectionName, nameof(IdempotencyOptions.RetentionHours), options.RetentionHours, 1, 168);
        OptionRange.Check(failures, IdempotencyOptions.SectionName, nameof(IdempotencyOptions.LeaseSeconds), options.LeaseSeconds, 1, 3600);
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
