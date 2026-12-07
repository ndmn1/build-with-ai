using System.Diagnostics;
using Acme.Ticketing.Api.Options;
using Acme.Ticketing.Application.Caching;
using Acme.Ticketing.Application.CheckIns;
using Acme.Ticketing.Application.Jobs;
using Acme.Ticketing.Application.Live;
using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Application.Notifications;
using Microsoft.Extensions.Options;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Acme.Ticketing.Api.Observability;

/// <summary>
/// Tracing and metrics (OBS-05, research R14): ASP.NET Core and HttpClient spans, runtime and ASP.NET
/// Core metrics, and an OTLP exporter only when <c>OpenTelemetry:OtlpEndpoint</c> is set. Database spans
/// are registered by Infrastructure, which owns the provider. The exporters are created from the
/// validated settings when the providers are built, so settings added by the host are honoured.
/// </summary>
public static class OpenTelemetrySetup
{
    public static IServiceCollection AddApiOpenTelemetry(this IServiceCollection services)
    {
        services.AddOptions<OpenTelemetryOptions>()
            .BindConfiguration(OpenTelemetryOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<OpenTelemetryOptions>, OpenTelemetryOptionsValidator>();

        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddDetector(sp =>
            {
                var options = sp.GetRequiredService<IOptions<OpenTelemetryOptions>>().Value;
                return new ServiceResourceDetector(options.ServiceName, LoggingSetup.ApplicationVersion);
            }))
            .WithTracing(tracing => tracing
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddSource(ConsumerRunner.ActivitySourceName) // messaging.consume and, with the same source name, the relay span messaging.relay.publish
                .AddSource(NotificationDispatcher.ActivitySourceName) // notifications.send
                .AddProcessor(sp => CreateTraceExportProcessor(sp.GetRequiredService<IOptions<OpenTelemetryOptions>>().Value)))
            .WithMetrics(metrics => metrics
                .AddAspNetCoreInstrumentation()
                .AddRuntimeInstrumentation()
                .AddMeter(JobTelemetry.MeterName)
                .AddMeter(CheckInTelemetry.MeterName)
                .AddMeter(CacheTelemetry.MeterName)
                .AddMeter(MessagingTelemetry.MeterName)
                .AddMeter(NotificationTelemetry.MeterName)
                .AddMeter(LiveTelemetry.MeterName)
                .AddReader(sp => CreateMetricReader(sp.GetRequiredService<IOptions<OpenTelemetryOptions>>().Value)));

        return services;
    }

    private static BaseProcessor<Activity> CreateTraceExportProcessor(OpenTelemetryOptions options) =>
        options.OtlpEndpointUri is { } endpoint
            ? new BatchActivityExportProcessor(new OtlpTraceExporter(new OtlpExporterOptions { Endpoint = endpoint }))
            : new NoExportProcessor();

    private static PeriodicExportingMetricReader CreateMetricReader(OpenTelemetryOptions options) =>
        new PeriodicExportingMetricReader(
            options.OtlpEndpointUri is { } endpoint
                ? new OtlpMetricExporter(new OtlpExporterOptions { Endpoint = endpoint })
                : new NoopMetricExporter());

    private sealed class ServiceResourceDetector(string serviceName, string version) : IResourceDetector
    {
        public Resource Detect() =>
            ResourceBuilder.CreateEmpty().AddService(serviceName, serviceVersion: version).Build();
    }

    /// <summary>Stands in for the trace exporter when export is off; spans are still created for logs and other listeners.</summary>
    private sealed class NoExportProcessor : BaseProcessor<Activity>;

    /// <summary>Keeps the metric pipeline valid when export is off; collected values are discarded.</summary>
    private sealed class NoopMetricExporter : BaseExporter<Metric>
    {
        public override ExportResult Export(in Batch<Metric> batch) => ExportResult.Success;
    }
}
