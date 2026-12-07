using Acme.Ticketing.Application;
using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Acme.Ticketing.Operations;

/// <summary>
/// Builds what the commands need and nothing else: configuration like the service's (settings files, environment, development user
/// secrets), the Application and Infrastructure registrations, and the few services the database context needs outside a request. No host is
/// created, and every hosted service the layers register is removed, so no worker, job, migration or broker connection can start from here.
/// </summary>
public static class OperationsServices
{
    private const string UserSecretsId = "acme-ticketing-api-7d3f2c1e";

    public static IConfiguration BuildConfiguration()
    {
        var environment = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT")
            ?? Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT")
            ?? Environments.Production;
        var builder = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true)
            .AddJsonFile("../appsettings.json", optional: true)
            .AddJsonFile($"appsettings.{environment}.json", optional: true);
        if (string.Equals(environment, Environments.Development, StringComparison.OrdinalIgnoreCase))
        {
            // The same secret store the service uses locally (docs/operations/secrets.md).
            builder.AddUserSecrets(UserSecretsId);
        }

        return builder.AddEnvironmentVariables().Build();
    }

    public static ServiceProvider Build(IConfiguration configuration, Action<ILoggingBuilder>? logging = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var services = new ServiceCollection();
        services.AddSingleton(configuration);
        services.AddSingleton<IHostEnvironment>(new OperationsEnvironment(
            configuration["DOTNET_ENVIRONMENT"] ?? configuration["ASPNETCORE_ENVIRONMENT"] ?? Environments.Production));
        services.AddLogging(builder => logging?.Invoke(builder));
        services.AddApplication();
        services.AddInfrastructure(configuration);

        // What the database context's interceptors need outside a request. The user and the organizer come from the Application registrations
        // (the system actor; no organizer, because every query of the tool ignores the organizer filter on purpose).
        services.TryAddScoped<ICorrelationContext, OperationsCorrelation>();

        services.RemoveAll<IHostedService>();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = false });
    }

    /// <summary>Logs to standard error so standard output holds only the command's rows.</summary>
    public static ILoggingBuilder AddOperationsLogging(this ILoggingBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.SetMinimumLevel(LogLevel.Information);
        builder.AddFilter("Microsoft", LogLevel.Warning);
        return builder.AddSimpleConsole(options =>
        {
            options.SingleLine = true;
            options.TimestampFormat = "yyyy-MM-ddTHH:mm:ssZ ";
            options.UseUtcTimestamp = true;
        }).AddConsoleErrorOutput();
    }

    private static ILoggingBuilder AddConsoleErrorOutput(this ILoggingBuilder builder)
    {
        builder.Services.Configure<Microsoft.Extensions.Logging.Console.ConsoleLoggerOptions>(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
        return builder;
    }

    private sealed class OperationsCorrelation : ICorrelationContext
    {
        public string CorrelationId { get; } = Guid.CreateVersion7().ToString("N");
    }

    private sealed class OperationsEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "ticketing-ops";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}
