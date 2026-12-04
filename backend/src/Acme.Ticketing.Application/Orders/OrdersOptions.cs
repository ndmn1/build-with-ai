using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Application.Orders;

/// <summary>
/// Settings section <c>Orders</c> (data-model.md "Configuration", CB-04). The cross-section rule
/// <c>StalePaymentSeconds</c> &gt; <c>Payments:TimeoutSeconds</c> is checked by the Api's timeout order validator.
/// </summary>
public sealed class OrdersOptions
{
    public const string SectionName = "Orders";

    /// <summary>How long an order awaiting payment holds its tickets.</summary>
    public int HoldMinutes { get; set; } = 15;

    /// <summary>How long after the hold end the tickets stay held while a payment outcome is unknown (research R54).</summary>
    public int PaymentGraceMinutes { get; set; } = 10;

    public int MaxTicketsPerOrder { get; set; } = 10;

    /// <summary>After this many declined payments an order can't be paid again.</summary>
    public int MaxDeclinedPayments { get; set; } = 5;

    /// <summary>A pending attempt older than this is resolved by a lookup (its provider call must have ended).</summary>
    public int StalePaymentSeconds { get; set; } = 60;
}

public sealed class OrdersOptionsValidator : IValidateOptions<OrdersOptions>
{
    public ValidateOptionsResult Validate(string? name, OrdersOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();
        OptionRange.Check(failures, OrdersOptions.SectionName, nameof(OrdersOptions.HoldMinutes), options.HoldMinutes, 1, 120);
        OptionRange.Check(failures, OrdersOptions.SectionName, nameof(OrdersOptions.PaymentGraceMinutes), options.PaymentGraceMinutes, 1, 60);
        OptionRange.Check(failures, OrdersOptions.SectionName, nameof(OrdersOptions.MaxTicketsPerOrder), options.MaxTicketsPerOrder, 1, 100);
        OptionRange.Check(failures, OrdersOptions.SectionName, nameof(OrdersOptions.MaxDeclinedPayments), options.MaxDeclinedPayments, 1, 20);
        OptionRange.Check(failures, OrdersOptions.SectionName, nameof(OrdersOptions.StalePaymentSeconds), options.StalePaymentSeconds, 1, 600);
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}

/// <summary>Range checks whose messages name the full setting key (CB-04).</summary>
internal static class OptionRange
{
    public static void Check(List<string> failures, string section, string key, int value, int min, int max)
    {
        if (value < min || value > max)
        {
            failures.Add($"{section}:{key} must be between {min} and {max}.");
        }
    }
}
