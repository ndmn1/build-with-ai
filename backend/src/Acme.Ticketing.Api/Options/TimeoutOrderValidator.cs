using System.Globalization;
using Acme.Ticketing.Application.Jobs;
using Acme.Ticketing.Application.Orders;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Api.Options;

/// <summary>
/// The order the request timings must keep (plan.md "Key design notes" request timing, CB-04):
/// <c>Payments:TimeoutSeconds</c> &lt; <c>RequestLimits:TimeoutSeconds</c>, <c>Payments:TimeoutSeconds</c> &lt;
/// <c>Orders:StalePaymentSeconds</c>, and <c>Idempotency:LeaseSeconds</c> &gt; <c>RequestLimits:TimeoutSeconds</c> + 2 ×
/// <c>Payments:TimeoutSeconds</c>, so a claim can't lapse while its request still runs (a request makes at most two provider
/// calls, which don't stop when the client disconnects) and a pending attempt is only treated as stale after its call must
/// have ended. <c>Payments:TimeoutSeconds</c> is read from configuration (default 10): its options type is Infrastructure's,
/// which the Api may only reach from <c>Program</c>.
/// </summary>
public sealed class TimeoutOrderValidator(
    IOptions<RequestLimitsOptions> requestLimits,
    IOptions<OrdersOptions> orders,
    IConfiguration configuration) : IValidateOptions<IdempotencyOptions>
{
    public const int DefaultPaymentsTimeoutSeconds = 10;

    /// <summary>
    /// Reads <c>Payments:TimeoutSeconds</c> without throwing: a value that is not a whole number falls back to the default
    /// here, because <c>PaymentsOptionsValidator</c> reports it with the key and the range.
    /// </summary>
    public static int ReadPaymentsTimeout(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return int.TryParse(configuration["Payments:TimeoutSeconds"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)
            ? seconds
            : DefaultPaymentsTimeoutSeconds;
    }

    public ValidateOptionsResult Validate(string? name, IdempotencyOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var requestTimeout = requestLimits.Value.TimeoutSeconds;
        var paymentsTimeout = ReadPaymentsTimeout(configuration);
        var failures = new List<string>();

        if (paymentsTimeout >= requestTimeout)
        {
            failures.Add($"Payments:TimeoutSeconds ({paymentsTimeout}) must be less than RequestLimits:TimeoutSeconds ({requestTimeout}).");
        }

        if (orders.Value.StalePaymentSeconds <= paymentsTimeout)
        {
            failures.Add($"Orders:StalePaymentSeconds ({orders.Value.StalePaymentSeconds}) must be greater than Payments:TimeoutSeconds ({paymentsTimeout}).");
        }

        var minimumLease = requestTimeout + (2 * paymentsTimeout);
        if (options.LeaseSeconds <= minimumLease)
        {
            failures.Add(
                $"Idempotency:LeaseSeconds ({options.LeaseSeconds}) must be greater than RequestLimits:TimeoutSeconds + 2 × Payments:TimeoutSeconds ({minimumLease}).");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}

/// <summary>
/// The lease rule of the background jobs (research R77, <c>contracts/jobs-settings.md</c>, CB-04):
/// <c>Jobs:LeaseSeconds</c> &gt; 2 × <c>Payments:TimeoutSeconds</c> + 10, because the lease is renewed after each item and
/// one item makes at most two provider calls, so the lease can't lapse while an item runs.
/// </summary>
public sealed class JobsLeaseValidator(IConfiguration configuration) : IValidateOptions<JobsOptions>
{
    public ValidateOptionsResult Validate(string? name, JobsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var paymentsTimeout = TimeoutOrderValidator.ReadPaymentsTimeout(configuration);
        var minimum = (2 * paymentsTimeout) + 10;
        return options.LeaseSeconds > minimum
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(
                $"Jobs:LeaseSeconds ({options.LeaseSeconds}) must be greater than 2 × Payments:TimeoutSeconds + 10 ({minimum}).");
    }
}
