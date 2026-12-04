using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Infrastructure.Payments;

/// <summary>Which payment provider adapter the service uses (research R58).</summary>
public enum PaymentProviderKind
{
    /// <summary>The sandbox HTTP contract of contracts/payment-provider.md, through the resilient typed client.</summary>
    Http,

    /// <summary>The in-memory sandbox; Development and Testing only.</summary>
    Simulated,
}

/// <summary>
/// Settings section <c>Payments</c> (data-model.md "Configuration", CB-04, INT-03). <see cref="ApiKey"/> is a secret: user
/// secrets or <c>.env</c> locally, AWS Secrets Manager when deployed, never <c>appsettings*.json</c> (SEC-04, CB-05). The
/// cross-section rule <c>TimeoutSeconds</c> &lt; <c>RequestLimits:TimeoutSeconds</c> is checked by the Api.
/// </summary>
public sealed class PaymentsOptions
{
    public const string SectionName = "Payments";

    public const int DefaultTimeoutSeconds = 10;

    /// <summary><c>Http</c> or <c>Simulated</c>; defaults to <c>Simulated</c> in Development and Testing, required elsewhere.</summary>
    public string? Provider { get; set; }

    public string? BaseUrl { get; set; }

    public string? ApiKey { get; set; }

    /// <summary>The total time one provider call may take, retries included.</summary>
    public int TimeoutSeconds { get; set; } = DefaultTimeoutSeconds;

    public PaymentsCircuitBreakerOptions CircuitBreaker { get; set; } = new();

    /// <summary>
    /// Simulated provider only: how long a <c>tok_sandbox_slow</c> call takes before it fails as an unanswered call. When not set,
    /// it is <see cref="TimeoutSeconds"/> plus one second, so the call really outlasts the provider timeout (FR-316). Tests set a
    /// short value.
    /// </summary>
    public int? SimulatedSlowDelayMilliseconds { get; set; }

    /// <summary>The parsed provider. A method, so validation never evaluates it on a bad value.</summary>
    public PaymentProviderKind GetProviderKind() => Enum.Parse<PaymentProviderKind>(Provider ?? string.Empty, ignoreCase: true);
}

/// <summary>
/// The payment client's circuit breaker: it opens when <see cref="FailureRatio"/> of at least <see cref="MinimumThroughput"/>
/// calls in <see cref="SamplingDurationSeconds"/> fail, and stays open for <see cref="BreakDurationSeconds"/>.
/// </summary>
public sealed class PaymentsCircuitBreakerOptions
{
    public double FailureRatio { get; set; } = 0.5;

    public int BreakDurationSeconds { get; set; } = 30;

    public int MinimumThroughput { get; set; } = 10;

    public int SamplingDurationSeconds { get; set; } = 30;
}

/// <summary>Defaults the provider to <c>Simulated</c> in Development and Testing when none is set.</summary>
public sealed class PaymentsOptionsSetup(IHostEnvironment environment) : IPostConfigureOptions<PaymentsOptions>
{
    public void PostConfigure(string? name, PaymentsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.Provider) && PaymentsOptionsValidator.AllowsSimulated(environment))
        {
            options.Provider = nameof(PaymentProviderKind.Simulated);
        }
    }
}

public sealed class PaymentsOptionsValidator(IHostEnvironment environment) : IValidateOptions<PaymentsOptions>
{
    private const string Prefix = PaymentsOptions.SectionName;

    public static bool AllowsSimulated(IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return environment.IsDevelopment() || environment.IsEnvironment("Testing");
    }

    public ValidateOptionsResult Validate(string? name, PaymentsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();

        if (!Enum.TryParse<PaymentProviderKind>(options.Provider, ignoreCase: true, out var provider)
            || !Enum.IsDefined(provider) || char.IsDigit(options.Provider!.Trim()[0]))
        {
            failures.Add($"{Prefix}:Provider is required and must be Http or Simulated.");
        }
        else if (provider == PaymentProviderKind.Simulated && !AllowsSimulated(environment))
        {
            failures.Add($"{Prefix}:Provider Simulated is only allowed in Development and Testing; use Http.");
        }
        else if (provider == PaymentProviderKind.Http)
        {
            if (!Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out var url)
                || (url.Scheme != Uri.UriSchemeHttps && !(url.Scheme == Uri.UriSchemeHttp && environment.IsDevelopment())))
            {
                failures.Add($"{Prefix}:BaseUrl must be an absolute HTTPS URL (HTTP is allowed in Development).");
            }

            if (string.IsNullOrWhiteSpace(options.ApiKey))
            {
                failures.Add($"{Prefix}:ApiKey is required with the Http provider. Set it with user secrets locally or Payments__ApiKey when deployed.");
            }
        }

        if (options.TimeoutSeconds is < 1 or > 30)
        {
            failures.Add($"{Prefix}:TimeoutSeconds must be between 1 and 30.");
        }

        if (options.SimulatedSlowDelayMilliseconds is < 0 or > 120_000)
        {
            failures.Add($"{Prefix}:SimulatedSlowDelayMilliseconds must be between 0 and 120000.");
        }

        var breaker = options.CircuitBreaker;
        if (breaker is null)
        {
            failures.Add($"{Prefix}:CircuitBreaker is required.");
        }
        else
        {
            if (breaker.FailureRatio is <= 0 or > 1)
            {
                failures.Add($"{Prefix}:CircuitBreaker:FailureRatio must be greater than 0 and at most 1.");
            }

            if (breaker.BreakDurationSeconds is < 1 or > 3600)
            {
                failures.Add($"{Prefix}:CircuitBreaker:BreakDurationSeconds must be between 1 and 3600.");
            }

            if (breaker.MinimumThroughput is < 2 or > 1000)
            {
                failures.Add($"{Prefix}:CircuitBreaker:MinimumThroughput must be between 2 and 1000.");
            }

            if (breaker.SamplingDurationSeconds is < 1 or > 3600)
            {
                failures.Add($"{Prefix}:CircuitBreaker:SamplingDurationSeconds must be between 1 and 3600.");
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
