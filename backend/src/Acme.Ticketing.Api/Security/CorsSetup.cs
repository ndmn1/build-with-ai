using Microsoft.Extensions.Options;
using FrameworkCorsOptions = Microsoft.AspNetCore.Cors.Infrastructure.CorsOptions;

namespace Acme.Ticketing.Api.Security;

/// <summary>
/// Cross-site browser access (API-12, FR-122, FR-123; research R33): one default policy for the configured
/// origins only. Its middleware runs before authentication and rate limiting, so a preflight from any origin is
/// answered (with or without permission headers) and never refused, counted or logged as an error.
/// </summary>
public static class CorsSetup
{
    public static readonly string[] Methods = ["GET", "POST", "PUT", "DELETE"];

    public static readonly string[] RequestHeaders = ["Authorization", "Content-Type", "X-Correlation-ID"];

    public static readonly string[] ExposedHeaders = ["X-Correlation-ID", "Location", "Retry-After", "api-supported-versions"];

    public static IServiceCollection AddApiCors(this IServiceCollection services)
    {
        services.AddOptions<CorsOptions>().BindConfiguration(CorsOptions.SectionName).ValidateOnStart();
        services.AddSingleton<IValidateOptions<CorsOptions>, CorsOptionsValidator>();

        services.AddCors();
        services.AddOptions<FrameworkCorsOptions>()
            .Configure<IOptions<CorsOptions>>((cors, settings) => cors.AddDefaultPolicy(policy =>
            {
                var options = settings.Value;
                if (options.AllowedOrigins.Contains(CorsOptions.AnyOrigin))
                {
                    policy.AllowAnyOrigin();
                }
                else
                {
                    // An empty list permits no origin (FR-122). A predicate rather than WithOrigins, so every
                    // response carries Vary: Origin, also with a single listed origin (contracts/security-http.md).
                    var allowed = new HashSet<string>(options.AllowedOrigins, StringComparer.OrdinalIgnoreCase);
                    policy.SetIsOriginAllowed(allowed.Contains);
                }

                policy.WithMethods(Methods)
                    .WithHeaders(RequestHeaders)
                    .WithExposedHeaders(ExposedHeaders)
                    .SetPreflightMaxAge(TimeSpan.FromSeconds(options.PreflightMaxAgeSeconds));
                if (options.AllowCredentials)
                {
                    policy.AllowCredentials();
                }
            }));

        return services;
    }
}
