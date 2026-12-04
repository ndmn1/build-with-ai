using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.IntegrationTests.Configuration;

/// <summary>US1-4, CB-04: an invalid or missing setting stops startup with a message naming the key.</summary>
public sealed class StartupValidationTests
{
    [Theory]
    [InlineData("Database:ConnectionString", "", "Database:ConnectionString")]
    [InlineData("Database:Provider", "SqlServer", "Database:Provider")]
    [InlineData("RequestLimits:MaxRequestBodySizeBytes", "1023", "RequestLimits:MaxRequestBodySizeBytes")]
    [InlineData("RequestLimits:MaxRequestBodySizeBytes", "104857601", "RequestLimits:MaxRequestBodySizeBytes")]
    [InlineData("RequestLimits:TimeoutSeconds", "0", "RequestLimits:TimeoutSeconds")]
    [InlineData("RequestLimits:TimeoutSeconds", "301", "RequestLimits:TimeoutSeconds")]
    [InlineData("OpenTelemetry:OtlpEndpoint", "localhost:4317/v1", "OpenTelemetry:OtlpEndpoint")]
    [InlineData("HealthChecks:InternalNetworks:0", "10.0.0.0/33", "HealthChecks:InternalNetworks")]
    [InlineData("HttpsRedirection:HttpsPort", "0", "HttpsRedirection:HttpsPort")]
    [InlineData("HttpsRedirection:HttpsPort", "65536", "HttpsRedirection:HttpsPort")]
    [InlineData("ForwardedHeaders:KnownNetworks:0", "10.0.0.0/33", "ForwardedHeaders:KnownNetworks")]
    [InlineData("ForwardedHeaders:Enabled", "true", "ForwardedHeaders:KnownNetworks")]
    [InlineData("RateLimiting:Authenticated:PermitLimit", "0", "RateLimiting:Authenticated:PermitLimit")]
    [InlineData("RateLimiting:Authenticated:PermitLimit", "100001", "RateLimiting:Authenticated:PermitLimit")]
    [InlineData("RateLimiting:Authenticated:WindowSeconds", "0", "RateLimiting:Authenticated:WindowSeconds")]
    [InlineData("RateLimiting:Authenticated:WindowSeconds", "3601", "RateLimiting:Authenticated:WindowSeconds")]
    [InlineData("RateLimiting:Anonymous:PermitLimit", "0", "RateLimiting:Anonymous:PermitLimit")]
    [InlineData("RateLimiting:Anonymous:PermitLimit", "100001", "RateLimiting:Anonymous:PermitLimit")]
    [InlineData("RateLimiting:Anonymous:WindowSeconds", "0", "RateLimiting:Anonymous:WindowSeconds")]
    [InlineData("RateLimiting:Anonymous:WindowSeconds", "3601", "RateLimiting:Anonymous:WindowSeconds")]
    [InlineData("Orders:HoldMinutes", "0", "Orders:HoldMinutes")]
    [InlineData("Orders:HoldMinutes", "121", "Orders:HoldMinutes")]
    [InlineData("Orders:PaymentGraceMinutes", "0", "Orders:PaymentGraceMinutes")]
    [InlineData("Orders:PaymentGraceMinutes", "61", "Orders:PaymentGraceMinutes")]
    [InlineData("Orders:MaxTicketsPerOrder", "0", "Orders:MaxTicketsPerOrder")]
    [InlineData("Orders:MaxTicketsPerOrder", "101", "Orders:MaxTicketsPerOrder")]
    [InlineData("Orders:MaxDeclinedPayments", "0", "Orders:MaxDeclinedPayments")]
    [InlineData("Orders:MaxDeclinedPayments", "21", "Orders:MaxDeclinedPayments")]
    [InlineData("Orders:StalePaymentSeconds", "0", "Orders:StalePaymentSeconds")]
    [InlineData("Orders:StalePaymentSeconds", "601", "Orders:StalePaymentSeconds")]
    [InlineData("Idempotency:RetentionHours", "0", "Idempotency:RetentionHours")]
    [InlineData("Idempotency:RetentionHours", "169", "Idempotency:RetentionHours")]
    [InlineData("Idempotency:LeaseSeconds", "0", "Idempotency:LeaseSeconds")]
    [InlineData("Idempotency:LeaseSeconds", "3601", "Idempotency:LeaseSeconds")]
    [InlineData("Idempotency:LeaseSeconds", "30", "Idempotency:LeaseSeconds")]
    [InlineData("Idempotency:LeaseSeconds", "50", "Idempotency:LeaseSeconds")]
    [InlineData("RateLimiting:Purchase:PermitLimit", "0", "RateLimiting:Purchase:PermitLimit")]
    [InlineData("RateLimiting:Purchase:WindowSeconds", "0", "RateLimiting:Purchase:WindowSeconds")]
    [InlineData("Payments:Provider", "Bogus", "Payments:Provider")]
    [InlineData("Payments:Provider", "1", "Payments:Provider")]
    [InlineData("Payments:Provider", "Http", "Payments:BaseUrl")]
    [InlineData("Payments:TimeoutSeconds", "0", "Payments:TimeoutSeconds")]
    [InlineData("Payments:TimeoutSeconds", "31", "Payments:TimeoutSeconds")]
    [InlineData("Payments:TimeoutSeconds", "30", "Payments:TimeoutSeconds")]
    [InlineData("Orders:StalePaymentSeconds", "10", "Orders:StalePaymentSeconds")]
    [InlineData("Payments:CircuitBreaker:FailureRatio", "0", "Payments:CircuitBreaker:FailureRatio")]
    [InlineData("Payments:CircuitBreaker:BreakDurationSeconds", "0", "Payments:CircuitBreaker:BreakDurationSeconds")]
    [InlineData("Jobs:OrderExpiry:IntervalSeconds", "1", "Jobs:OrderExpiry:IntervalSeconds")]
    [InlineData("Jobs:OrderExpiry:BatchSize", "5001", "Jobs:OrderExpiry:BatchSize")]
    [InlineData("Jobs:PaymentSettlement:IntervalSeconds", "86401", "Jobs:PaymentSettlement:IntervalSeconds")]
    [InlineData("Jobs:IdempotencyPurge:BatchSize", "0", "Jobs:IdempotencyPurge:BatchSize")]
    [InlineData("Jobs:ItemBackoffMaxSeconds", "30", "Jobs:ItemBackoffMaxSeconds")]
    [InlineData("Jobs:LeaseSeconds", "20", "Jobs:LeaseSeconds")]
    [InlineData("Jobs:LeaseSeconds", "3601", "Jobs:LeaseSeconds")]
    [InlineData("Jobs:RunRetryLimit", "11", "Jobs:RunRetryLimit")]
    [InlineData("Jobs:ClockSkewToleranceSeconds", "61", "Jobs:ClockSkewToleranceSeconds")]
    public void Startup_fails_naming_the_invalid_setting(string key, string value, string expectedKeyInMessage)
    {
        var failure = StartupFailure(new ApiFactoryOptions
        {
            Settings = new Dictionary<string, string?> { [key] = value },
        });

        failure.Message.ShouldContain(expectedKeyInMessage);
    }

    /// <summary>contracts/configuration.md "Authentication" and "Identity claims" (FR-102, FR-105, CB-04).</summary>
    [Theory]
    [InlineData("Production", "Authentication:Schemes:Bearer:Authority", "", "Authentication:Schemes:Bearer:Authority")]
    [InlineData("Staging", "Authentication:Schemes:Bearer:Authority", "", "Authentication:Schemes:Bearer:Authority")]
    [InlineData("Production", "Authentication:Schemes:Bearer:Authority", "http://login.example.com/realms/acme", "Authentication:Schemes:Bearer:Authority")]
    [InlineData("Production", "Authentication:Schemes:Bearer:Authority", "login.example.com", "Authentication:Schemes:Bearer:Authority")]
    [InlineData("Production", "Authentication:Schemes:Bearer:SigningKeys:0:Value", "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=", "Authentication:Schemes:Bearer:SigningKeys")]
    [InlineData("Staging", "Authentication:Schemes:Bearer:SigningKeys:0:Value", "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=", "Authentication:Schemes:Bearer:SigningKeys")]
    [InlineData("Production", "Authentication:Schemes:Bearer:RequireHttpsMetadata", "false", "Authentication:Schemes:Bearer:RequireHttpsMetadata")]
    [InlineData("Testing", "Authentication:Schemes:Bearer:ValidAudiences:0", "", "Authentication:Schemes:Bearer:ValidAudiences")]
    [InlineData("Production", "Authentication:Schemes:Bearer:ValidAudiences:0", " ", "Authentication:Schemes:Bearer:ValidAudiences")]
    [InlineData("Testing", "Identity:Claims:UserId", "", "Identity:Claims:UserId")]
    [InlineData("Testing", "Identity:Claims:DisplayName", "", "Identity:Claims:DisplayName")]
    [InlineData("Testing", "Identity:Claims:Tenant", " ", "Identity:Claims:Tenant")]
    [InlineData("Testing", "Identity:Claims:Roles", "", "Identity:Claims:Roles")]
    [InlineData("Testing", "Identity:ClockSkewSeconds", "-1", "Identity:ClockSkewSeconds")]
    [InlineData("Testing", "Identity:ClockSkewSeconds", "301", "Identity:ClockSkewSeconds")]
    [InlineData("Production", "Payments:Provider", "Simulated", "Payments:Provider")]
    [InlineData("Staging", "Payments:Provider", "Simulated", "Payments:Provider")]
    [InlineData("Production", "Payments:Provider", "", "Payments:Provider")]
    [InlineData("Production", "Payments:BaseUrl", "", "Payments:BaseUrl")]
    [InlineData("Production", "Payments:BaseUrl", "http://payments.example.com/", "Payments:BaseUrl")]
    [InlineData("Production", "Payments:ApiKey", "", "Payments:ApiKey")]
    public void Startup_fails_naming_an_invalid_authentication_setting(string environment, string key, string value, string expectedKeyInMessage)
    {
        var failure = StartupFailure(new ApiFactoryOptions
        {
            Environment = environment,
            Settings = new Dictionary<string, string?> { [key] = value },
        });

        failure.Message.ShouldContain(expectedKeyInMessage);
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Testing")]
    public void Local_signing_keys_and_plain_http_metadata_are_accepted_in_development_and_testing(string environment)
    {
        using var factory = new ApiFactory(new ApiFactoryOptions
        {
            Environment = environment,
            Settings = new Dictionary<string, string?>
            {
                ["Authentication:Schemes:Bearer:Authority"] = "http://localhost:8080/realms/acme",
                ["Authentication:Schemes:Bearer:RequireHttpsMetadata"] = "false",
            },
        });

        factory.CreateClient().Dispose();
    }

    /// <summary>contracts/configuration.md "Removed": the organizer comes from the credential now (FR-124).</summary>
    [Theory]
    [InlineData("")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("not-a-guid")]
    [InlineData("0193f1d2-0000-7000-8000-0000000000ff")]
    public void A_leftover_default_tenant_setting_is_ignored(string value)
    {
        using var factory = new ApiFactory(new ApiFactoryOptions
        {
            Settings = new Dictionary<string, string?> { ["Tenancy:DefaultTenantId"] = value },
        });

        factory.CreateClient().Dispose();
    }

    /// <summary>contracts/configuration.md "CORS" (US6-4, FR-123, API-12).</summary>
    [Theory]
    [InlineData("https://portal.acme.example/app")]
    [InlineData("https://portal.acme.example/")]
    [InlineData("https://portal.acme.example?x=1")]
    [InlineData("ftp://portal.acme.example")]
    [InlineData("portal.acme.example")]
    [InlineData("")]
    public void Startup_fails_on_an_origin_that_is_not_a_bare_http_origin(string origin)
    {
        var failure = StartupFailure(new ApiFactoryOptions
        {
            Settings = new Dictionary<string, string?> { ["Cors:AllowedOrigins:0"] = origin },
        });

        failure.Message.ShouldContain("Cors:AllowedOrigins");
    }

    [Fact]
    public void Startup_fails_when_any_origin_is_allowed_with_credentials()
    {
        var failure = StartupFailure(new ApiFactoryOptions
        {
            Settings = new Dictionary<string, string?>
            {
                ["Cors:AllowedOrigins:0"] = "*",
                ["Cors:AllowCredentials"] = "true",
            },
        });

        failure.Message.ShouldContain("Cors:AllowedOrigins");
        failure.Message.ShouldContain("Cors:AllowCredentials");
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("86401")]
    public void Startup_fails_on_a_preflight_max_age_out_of_range(string value)
    {
        var failure = StartupFailure(new ApiFactoryOptions
        {
            Settings = new Dictionary<string, string?> { ["Cors:PreflightMaxAgeSeconds"] = value },
        });

        failure.Message.ShouldContain("Cors:PreflightMaxAgeSeconds");
    }

    [Fact]
    public void Any_origin_without_credentials_and_listed_origins_with_credentials_are_accepted()
    {
        using (var anyOrigin = new ApiFactory(new ApiFactoryOptions { Settings = new Dictionary<string, string?> { ["Cors:AllowedOrigins:0"] = "*" } }))
        {
            anyOrigin.CreateClient().Dispose();
        }

        using var listed = new ApiFactory(new ApiFactoryOptions
        {
            Settings = new Dictionary<string, string?>
            {
                ["Cors:AllowedOrigins:0"] = "https://portal.acme.example",
                ["Cors:AllowedOrigins:1"] = "http://localhost:3000",
                ["Cors:AllowCredentials"] = "true",
            },
        });
        listed.CreateClient().Dispose();
    }

    [Fact]
    public void Startup_fails_when_migrations_would_be_applied_in_production()
    {
        var failure = StartupFailure(new ApiFactoryOptions
        {
            Environment = "Production",
            Settings = new Dictionary<string, string?> { ["Database:ApplyMigrationsOnStartup"] = "true" },
        });

        failure.Message.ShouldContain("Database:ApplyMigrationsOnStartup");
    }

    /// <summary>
    /// Feature 004 (T067): the request timings, the request with a lease that can't lapse during its two provider calls,
    /// and HTTP for the provider only in Development.
    /// </summary>
    [Fact]
    public void A_lease_that_could_lapse_during_two_provider_calls_fails_naming_it()
    {
        var failure = StartupFailure(new ApiFactoryOptions
        {
            Settings = new Dictionary<string, string?>
            {
                ["RequestLimits:TimeoutSeconds"] = "30",
                ["Payments:TimeoutSeconds"] = "10",
                ["Idempotency:LeaseSeconds"] = "50",
            },
        });

        failure.Message.ShouldContain("Idempotency:LeaseSeconds");
    }

    /// <summary>T129: <c>Payments:TimeoutSeconds</c> must stay strictly below <c>RequestLimits:TimeoutSeconds</c>.</summary>
    [Theory]
    [InlineData("20", "20", false)]
    [InlineData("20", "25", false)]
    [InlineData("20", "19", true)]
    public void The_payments_timeout_must_be_less_than_the_request_timeout(string requestTimeout, string paymentsTimeout, bool valid)
    {
        var options = new ApiFactoryOptions
        {
            Settings = new Dictionary<string, string?>
            {
                ["RequestLimits:TimeoutSeconds"] = requestTimeout,
                ["Payments:TimeoutSeconds"] = paymentsTimeout,
            },
        };

        AssertTimingOutcome(options, valid, "Payments:TimeoutSeconds (" + paymentsTimeout + ") must be less than RequestLimits:TimeoutSeconds");
    }

    /// <summary>T129: <c>Orders:StalePaymentSeconds</c> must stay strictly above <c>Payments:TimeoutSeconds</c>.</summary>
    [Theory]
    [InlineData("10", "10", false)]
    [InlineData("10", "5", false)]
    [InlineData("10", "11", true)]
    public void The_stale_payment_window_must_be_greater_than_the_payments_timeout(string paymentsTimeout, string stalePaymentSeconds, bool valid)
    {
        var options = new ApiFactoryOptions
        {
            Settings = new Dictionary<string, string?>
            {
                ["Payments:TimeoutSeconds"] = paymentsTimeout,
                ["Orders:StalePaymentSeconds"] = stalePaymentSeconds,
            },
        };

        AssertTimingOutcome(options, valid, "Orders:StalePaymentSeconds (" + stalePaymentSeconds + ") must be greater than Payments:TimeoutSeconds");
    }

    /// <summary>T012: <c>Jobs:LeaseSeconds</c> must exceed 2 × <c>Payments:TimeoutSeconds</c> + 10 (research R77).</summary>
    [Theory]
    [InlineData("10", "30", false)]
    [InlineData("10", "31", true)]
    [InlineData("20", "50", false)]
    [InlineData("20", "51", true)]
    public void The_job_lease_must_outlast_two_provider_calls(string paymentsTimeout, string leaseSeconds, bool valid)
    {
        var options = new ApiFactoryOptions
        {
            Settings = new Dictionary<string, string?>
            {
                ["Payments:TimeoutSeconds"] = paymentsTimeout,
                ["Jobs:LeaseSeconds"] = leaseSeconds,
            },
        };

        AssertTimingOutcome(options, valid, "Jobs:LeaseSeconds (" + leaseSeconds + ") must be greater than 2 × Payments:TimeoutSeconds + 10");
    }

    private static void AssertTimingOutcome(ApiFactoryOptions options, bool valid, string expectedMessage)
    {
        if (valid)
        {
            using var accepted = new ApiFactory(options);
            accepted.CreateClient().Dispose();
            return;
        }

        StartupFailure(options).Message.ShouldContain(expectedMessage);
    }

    [Fact]
    public void An_http_provider_url_is_accepted_in_development_and_https_with_a_key_everywhere()
    {
        using (var development = new ApiFactory(new ApiFactoryOptions
        {
            Environment = "Development",
            Settings = new Dictionary<string, string?>
            {
                ["Payments:Provider"] = "Http",
                ["Payments:BaseUrl"] = "http://localhost:5099/",
                ["Payments:ApiKey"] = "dev-key",
            },
        }))
        {
            development.CreateClient().Dispose();
        }

        using var production = new ApiFactory(new ApiFactoryOptions
        {
            Environment = "Production",
            Settings = new Dictionary<string, string?>
            {
                ["Payments:Provider"] = "Http",
                ["Payments:BaseUrl"] = "https://sandbox.payments.example.com/",
                ["Payments:ApiKey"] = "prod-key",
            },
        });
        production.CreateClient().Dispose();
    }

    [Fact]
    public void Startup_succeeds_with_valid_settings()
    {
        using var factory = new ApiFactory(new ApiFactoryOptions());

        factory.CreateClient().Dispose();
    }

    /// <summary>
    /// The startup failure: options validation, or the configuration binder rejecting a value it can't
    /// convert (for example an empty GUID). Both name the offending key.
    /// </summary>
    private static Exception StartupFailure(ApiFactoryOptions options)
    {
        using var factory = new ApiFactory(options);
        var exception = Should.Throw<Exception>(() => factory.CreateClient());
        return Flatten(exception).FirstOrDefault(e => e is OptionsValidationException
                || (e is InvalidOperationException && e.Message.StartsWith("Failed to convert configuration value", StringComparison.Ordinal)))
            ?? throw new ShouldAssertException($"Expected a settings validation failure but got: {exception}");
    }

    private static IEnumerable<Exception> Flatten(Exception exception)
    {
        yield return exception;
        var inner = exception is AggregateException aggregate ? aggregate.InnerExceptions : [exception.InnerException!];
        foreach (var child in inner.Where(e => e is not null))
        {
            foreach (var nested in Flatten(child))
            {
                yield return nested;
            }
        }
    }
}
