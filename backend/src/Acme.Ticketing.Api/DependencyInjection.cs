using Acme.Ticketing.Api.Idempotency;
using Acme.Ticketing.Api.Infrastructure;
using Acme.Ticketing.Api.Live;
using Acme.Ticketing.Api.Middleware;
using Acme.Ticketing.Api.Observability;
using Acme.Ticketing.Api.OpenApi;
using Acme.Ticketing.Api.Options;
using Acme.Ticketing.Api.Security;
using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Jobs;
using Acme.Ticketing.Application.Orders;
using Asp.Versioning;
using FluentValidation;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.HttpsPolicy;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Api;

/// <summary>The Api layer's single composition root (CB-03): service registration and the request pipeline.</summary>
public static class DependencyInjection
{
    public const string ReadyTag = "ready";

    public static WebApplicationBuilder AddApi(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;

        builder.AddApiLogging();

        services.AddSingleton<IRuntimeEnvironment, HostRuntimeEnvironment>();
        services.AddScoped<CorrelationContext>();
        services.AddScoped<ICorrelationContext>(sp => sp.GetRequiredService<CorrelationContext>());
        services.AddScoped<ICorrelationContextWriter>(sp => sp.GetRequiredService<CorrelationContext>());

        // Controllers: validation before the action, envelope after it, strict UTC timestamps (API-04, API-05, R5).
        services
            .AddControllers(options =>
            {
                options.Filters.Add<ValidationActionFilter>();
                options.Filters.Add<EnvelopeResultFilter>();
                options.ModelBinderProviders.Insert(0, new StrictDateTimeOffsetModelBinderProvider());
            })
            .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new StrictUtcDateTimeOffsetConverter()))
            .ConfigureApiBehaviorOptions(options => options.InvalidModelStateResponseFactory = ModelBindingProblemFactory.Create);
        services.AddValidatorsFromAssembly(typeof(DependencyInjection).Assembly, includeInternalTypes: true);

        // URL-segment versioning: /api/v1/... (API-02).
        services
            .AddApiVersioning(options =>
            {
                options.DefaultApiVersion = new ApiVersion(1, 0);
                options.ReportApiVersions = true;
                options.ApiVersionReader = new UrlSegmentApiVersionReader();
            })
            .AddMvc()
            .AddApiExplorer(options =>
            {
                options.GroupNameFormat = "'v'VVV";
                options.SubstituteApiVersionInUrl = true;
            });

        // Errors: one ProblemDetails format, one handler, logged once (API-06, API-07).
        services.AddApiProblemDetails();
        services.AddExceptionHandler<GlobalExceptionHandler>();
        services.Configure<ExceptionHandlerOptions>(options =>
            options.SuppressDiagnosticsCallback = context => context.ExceptionHandledBy == ExceptionHandledType.ExceptionHandlerService);

        // Who is calling and what they may do (SEC-01, SEC-02).
        services.AddApiAuthentication();
        services.AddApiAuthorization();
        services.AddApiRateLimiting();
        services.AddApiCors();

        services.AddApiDocs();
        services.AddApiOpenTelemetry();
        services.AddApiLive();

        // Health endpoints; the checks themselves are registered by Infrastructure (OBS-04).
        services.AddOptions<HealthChecksOptions>().BindConfiguration(HealthChecksOptions.SectionName).ValidateOnStart();
        services.AddSingleton<IPostConfigureOptions<HealthChecksOptions>, HealthChecksOptionsSetup>();
        services.AddSingleton<IValidateOptions<HealthChecksOptions>, HealthChecksOptionsValidator>();
        services.AddHealthChecks();

        // Request limits (API-13, clarification Q5).
        services.AddOptions<RequestLimitsOptions>()
            .BindConfiguration(RequestLimitsOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<KestrelServerOptions>()
            .Configure<IOptions<RequestLimitsOptions>>((kestrel, limits) =>
                kestrel.Limits.MaxRequestBodySize = limits.Value.MaxRequestBodySizeBytes);
        services.AddSingleton<IValidateOptions<IdempotencyOptions>, TimeoutOrderValidator>();
        services.AddSingleton<IValidateOptions<JobsOptions>, JobsLeaseValidator>();
        services.AddRequestTimeouts();
        services.AddOptions<RequestTimeoutOptions>()
            .Configure<IOptions<RequestLimitsOptions>>((timeouts, limits) => timeouts.DefaultPolicy = new RequestTimeoutPolicy
            {
                Timeout = TimeSpan.FromSeconds(limits.Value.TimeoutSeconds),
                TimeoutStatusCode = StatusCodes.Status504GatewayTimeout,
            });

        // Transport security (API-13, research R15).
        services.AddOptions<ForwardedHeadersSettings>().BindConfiguration(ForwardedHeadersSettings.SectionName).ValidateOnStart();
        services.AddSingleton<IValidateOptions<ForwardedHeadersSettings>, ForwardedHeadersSettingsValidator>();
        services.AddOptions<HttpsRedirectionSettings>()
            .BindConfiguration(HttpsRedirectionSettings.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<HttpsRedirectionOptions>()
            .Configure<IOptions<HttpsRedirectionSettings>>((redirect, settings) =>
            {
                if (settings.Value.HttpsPort is { } port)
                {
                    redirect.HttpsPort = port;
                }
            });
        services.AddOptions<ForwardedHeadersOptions>()
            .Configure<IOptions<ForwardedHeadersSettings>>((options, settings) =>
            {
                // Original scheme and client address only, and only from the configured proxies: the host
                // header is not forwarded, and a direct caller can't spoof the address or scheme.
                options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
                options.KnownIPNetworks.Clear();
                options.KnownProxies.Clear();
                foreach (var network in settings.Value.KnownNetworks)
                {
                    options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
                }
            });

        // Outbound calls carry the correlation ID (FR-008).
        services.AddTransient<CorrelationIdDelegatingHandler>();
        services.ConfigureHttpClientDefaults(client => client.AddHttpMessageHandler<CorrelationIdDelegatingHandler>());

        // Graceful shutdown (OBS-06).
        services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(30));

        return builder;
    }

    public static WebApplication UseApi(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        // Order: plan.md "Key design notes → Request flow".
        app.UseMiddleware<CorrelationIdMiddleware>();
        app.UseMiddleware<SecurityHeadersMiddleware>();
        if (app.Services.GetRequiredService<IOptions<ForwardedHeadersSettings>>().Value.Enabled)
        {
            app.UseForwardedHeaders();
        }

        app.UseApiRequestLogging();
        app.UseMiddleware<ErrorResponseLoggingMiddleware>();
        app.UseExceptionHandler();
        app.UseStatusCodePages();
        if (!app.Environment.IsDevelopment())
        {
            app.UseHsts();
            app.UseHttpsRedirection();
        }

        app.UseApiDocs();
        app.UseRouting();

        // CORS first, so a preflight from any origin is answered before anything can refuse it (FR-122).
        app.UseCors();

        // Authentication, then the request identity (claims → CurrentUser, TenantContext), then the rate limiter
        // (per user once authenticated, otherwise per address, before any 401 work), then the request limits,
        // then authorization, so a refusal precedes model binding, validation and data access (FR-112).
        app.UseAuthentication();
        app.UseMiddleware<RequestIdentityMiddleware>();
        app.UseRateLimiter();
        app.UseMiddleware<RequestBodyLimitMiddleware>();
        app.UseRequestTimeouts();
        app.UseAuthorization();
        app.UseApiLiveUnavailable();

        // After authorization, so 401, 403 and 429 never use up an Idempotency-Key (research R57).
        app.UseMiddleware<IdempotencyMiddleware>();

        app.MapHealthChecks("/health/live", new HealthCheckOptions
        {
            Predicate = _ => false,
            ResponseWriter = HealthResponseWriters.WriteAsync,
        }).AllowAnonymous().DisableRateLimiting();
        app.MapHealthChecks("/health/ready", new HealthCheckOptions
        {
            Predicate = registration => registration.Tags.Contains(ReadyTag),
            ResponseWriter = HealthResponseWriters.WriteAsync,
        }).AllowAnonymous().DisableRateLimiting();
        app.MapControllers();
        app.MapApiLive();

        return app;
    }
}
