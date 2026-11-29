using System.Reflection;
using Acme.Ticketing.Api.Options;
using Microsoft.Extensions.Options;
using Serilog;
using Serilog.Events;
using Serilog.Templates;

namespace Acme.Ticketing.Api.Observability;

/// <summary>
/// Configures Serilog once for the whole service (OBS-01, OBS-03, SEC-05; research R12). Outside
/// Development every line is one JSON object with <c>@t</c>, <c>@l</c>, <c>@m</c>, <c>CorrelationId</c>,
/// <c>TraceId</c>, <c>Environment</c>, <c>Version</c> and <c>UserId</c>; Development gets readable text.
/// Framework noise is at Warning, sensitive values are masked, and no request or response body or
/// header is ever logged.
/// </summary>
public static class LoggingSetup
{
    /// <summary>
    /// One JSON object per line. <c>@l</c> is always written (compact JSON omits it for Information),
    /// and the W3C trace and span IDs are written as <c>TraceId</c> / <c>SpanId</c>.
    /// </summary>
    public const string JsonTemplate =
        "{ {@t, @l, @m, @x, TraceId: @tr, SpanId: @sp, ..@p} }\n";

    private const string DevelopmentTemplate =
        "[{Timestamp:HH:mm:ss} {Level:u3}] {CorrelationId} {SourceContext}: {Message:lj}{NewLine}{Exception}";

    public static string ApplicationVersion { get; } =
        typeof(LoggingSetup).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "unknown";

    public static WebApplicationBuilder AddApiLogging(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.AddOptions<LoggingMaskOptions>().BindConfiguration(LoggingMaskOptions.SectionName);
        builder.Services.AddSingleton<IPostConfigureOptions<LoggingMaskOptions>, LoggingMaskOptionsSetup>();
        builder.Services.AddHttpContextAccessor();

        // Built from the service provider, so settings and sinks added by the host (or tests) apply.
        builder.Services.AddSerilog(Configure, preserveStaticLogger: true);
        return builder;
    }

    public static WebApplication UseApiRequestLogging(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        // One Information access line per request, whatever the outcome; errors are logged once elsewhere.
        // The host's logger, not the static Log.Logger, which this service leaves untouched.
        var logger = app.Services.GetRequiredService<Serilog.ILogger>();
        app.UseSerilogRequestLogging(options =>
        {
            options.Logger = logger;
            options.GetLevel = (_, _, _) => LogEventLevel.Information;
        });
        return app;
    }

    private static void Configure(IServiceProvider services, LoggerConfiguration logger)
    {
        var environment = services.GetRequiredService<IHostEnvironment>();
        var configuration = services.GetRequiredService<IConfiguration>();
        var masking = services.GetRequiredService<IOptions<LoggingMaskOptions>>().Value;

        logger
            .MinimumLevel.Information()
            .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
            .MinimumLevel.Override("Microsoft.Hosting.Lifetime", LogEventLevel.Information)
            .MinimumLevel.Override("System", LogEventLevel.Warning)

            // These middlewares log the failures that ErrorResponseLoggingMiddleware already logs once,
            // with the correlation ID (API-07): request timeouts (504) and the exception handler.
            .MinimumLevel.Override("Microsoft.AspNetCore.Http.Timeouts", LogEventLevel.Error)
            .MinimumLevel.Override("Microsoft.AspNetCore.Diagnostics.ExceptionHandlerMiddleware", LogEventLevel.Fatal)
            .ReadFrom.Configuration(configuration)
            .ReadFrom.Services(services)
            .Enrich.FromLogContext()
            .Enrich.WithProperty("Environment", environment.EnvironmentName)
            .Enrich.WithProperty("Version", ApplicationVersion)
            .Enrich.With(new CurrentUserEnricher(services.GetRequiredService<IHttpContextAccessor>()))
            .Destructure.With(new SensitiveDataDestructuringPolicy(masking))
            .Enrich.With(new SensitivePropertyMaskingEnricher(masking));

        if (environment.IsDevelopment())
        {
            logger.WriteTo.Console(outputTemplate: DevelopmentTemplate, formatProvider: System.Globalization.CultureInfo.InvariantCulture);
        }
        else
        {
            logger.WriteTo.Console(new ExpressionTemplate(JsonTemplate, formatProvider: System.Globalization.CultureInfo.InvariantCulture));
        }
    }
}
