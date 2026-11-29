using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.IntegrationTests.Configuration;

/// <summary>US1-4, CB-04: an invalid or missing setting stops startup with a message naming the key.</summary>
public sealed class StartupValidationTests
{
    [Theory]
    [InlineData("Database:ConnectionString", "", "Database:ConnectionString")]
    [InlineData("Tenancy:DefaultTenantId", "", "Tenancy:DefaultTenantId")]
    [InlineData("Tenancy:DefaultTenantId", "00000000-0000-0000-0000-000000000000", "Tenancy:DefaultTenantId")]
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
    public void Startup_fails_naming_the_invalid_setting(string key, string value, string expectedKeyInMessage)
    {
        var failure = StartupFailure(new ApiFactoryOptions
        {
            Settings = new Dictionary<string, string?> { [key] = value },
        });

        failure.Message.ShouldContain(expectedKeyInMessage);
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
