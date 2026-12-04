using Acme.Ticketing.Application.Orders;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Application.CheckIns;

/// <summary>
/// Settings section <c>CheckIn</c> (data-model.md "Options", feature 006 research R90, CB-04): how long before an event
/// starts and after it ends a ticket can be checked in. Both edges are inclusive. An invalid value stops startup naming the key.
/// </summary>
public sealed class CheckInOptions
{
    public const string SectionName = "CheckIn";

    /// <summary>One week, the largest period either side may be set to.</summary>
    public const int MaxMinutes = 10_080;

    public int OpenBeforeStartMinutes { get; set; } = 240;

    public int CloseAfterEndMinutes { get; set; } = 240;
}

public sealed class CheckInOptionsValidator : IValidateOptions<CheckInOptions>
{
    public ValidateOptionsResult Validate(string? name, CheckInOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();
        OptionRange.Check(failures, CheckInOptions.SectionName, nameof(CheckInOptions.OpenBeforeStartMinutes), options.OpenBeforeStartMinutes, 0, CheckInOptions.MaxMinutes);
        OptionRange.Check(failures, CheckInOptions.SectionName, nameof(CheckInOptions.CloseAfterEndMinutes), options.CloseAfterEndMinutes, 0, CheckInOptions.MaxMinutes);
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
