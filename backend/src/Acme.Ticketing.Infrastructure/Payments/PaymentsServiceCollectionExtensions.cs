using Acme.Ticketing.Application.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Polly;
using Polly.CircuitBreaker;

namespace Acme.Ticketing.Infrastructure.Payments;

/// <summary>
/// Registers the payment provider behind <see cref="IPaymentGateway"/> (INT-03, research R58): validated options, the
/// simulated or the HTTP adapter by <c>Payments:Provider</c>, and the typed client's resilience handler (total timeout,
/// retries for GET only, circuit breaker) plus the readiness check that reports the circuit.
/// </summary>
public static class PaymentsServiceCollectionExtensions
{
    public const string PipelineName = "payments";

    public const string HealthCheckName = "payment-provider";

    public static IServiceCollection AddPayments(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<PaymentsOptions>().Bind(configuration.GetSection(PaymentsOptions.SectionName)).ValidateOnStart();
        services.AddSingleton<IPostConfigureOptions<PaymentsOptions>, PaymentsOptionsSetup>();
        services.AddSingleton<IValidateOptions<PaymentsOptions>, PaymentsOptionsValidator>();

        services.AddSingleton<SimulatedPaymentGateway>();
        services.AddSingleton<PaymentCircuitState>();

        services
            .AddHttpClient<HttpPaymentGateway>((sp, client) =>
            {
                var settings = sp.GetRequiredService<IOptions<PaymentsOptions>>().Value;
                if (Uri.TryCreate(settings.BaseUrl, UriKind.Absolute, out var baseUrl))
                {
                    client.BaseAddress = baseUrl.AbsoluteUri.EndsWith('/') ? baseUrl : new Uri(baseUrl.AbsoluteUri + "/");
                }

                // The resilience handler owns every timeout.
                client.Timeout = Timeout.InfiniteTimeSpan;
            })
            .AddResilienceHandler(PipelineName, (pipeline, context) =>
            {
                var settings = context.ServiceProvider.GetRequiredService<IOptions<PaymentsOptions>>().Value;
                var timeout = TimeSpan.FromSeconds(settings.TimeoutSeconds);

                pipeline.AddTimeout(timeout);
                pipeline.AddRetry(new HttpRetryStrategyOptions
                {
                    MaxRetryAttempts = 2,
                    BackoffType = DelayBackoffType.Exponential,
                    Delay = TimeSpan.FromMilliseconds(200),
                    UseJitter = true,
                }.DisableForUnsafeHttpMethodsInPlace());
                pipeline.AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
                {
                    FailureRatio = settings.CircuitBreaker.FailureRatio,
                    MinimumThroughput = settings.CircuitBreaker.MinimumThroughput,
                    SamplingDuration = TimeSpan.FromSeconds(settings.CircuitBreaker.SamplingDurationSeconds),
                    BreakDuration = TimeSpan.FromSeconds(settings.CircuitBreaker.BreakDurationSeconds),
                    StateProvider = context.ServiceProvider.GetRequiredService<PaymentCircuitState>().Provider,
                });
                pipeline.AddTimeout(timeout);
            });

        services.AddTransient<IPaymentGateway>(sp =>
            sp.GetRequiredService<IOptions<PaymentsOptions>>().Value.GetProviderKind() == PaymentProviderKind.Http
                ? sp.GetRequiredService<HttpPaymentGateway>()
                : sp.GetRequiredService<SimulatedPaymentGateway>());

        services.AddHealthChecks().AddCheck<PaymentProviderHealthCheck>(HealthCheckName, tags: [DependencyInjection.ReadyTag]);
        return services;
    }

    private static HttpRetryStrategyOptions DisableForUnsafeHttpMethodsInPlace(this HttpRetryStrategyOptions options)
    {
        options.DisableForUnsafeHttpMethods();
        return options;
    }
}

/// <summary>The payment client's circuit breaker state, shared with the readiness check.</summary>
public sealed class PaymentCircuitState
{
    public CircuitBreakerStateProvider Provider { get; } = new();
}
