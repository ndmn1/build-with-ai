using System.Globalization;
using System.Threading.RateLimiting;
using Acme.Ticketing.Application.Identity;
using Acme.Ticketing.Application.Notifications;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Api.Security;

/// <summary>
/// Overuse protection (API-11, FR-119–FR-121; research R32): one global, partitioned fixed-window limiter. A
/// signed-in user is counted under <c>user:&lt;id&gt;</c>; a request without a valid credential under
/// <c>ip:&lt;address&gt;</c>, so guessing credentials is limited too. The partition key is the seam for a shared
/// (Redis) limiter in Phase 2 (INT-04). Counters are per instance.
/// </summary>
public static class RateLimitingSetup
{
    public const string TooManyRequestsType = "https://tools.ietf.org/html/rfc6585#section-4";

    /// <summary>The named policy on placing and paying orders (FR-324, research R65).</summary>
    public const string PurchasePolicy = "purchase";

    /// <summary>The named policy on the check-in action (feature 006 FR-518, research R90).</summary>
    public const string CheckInPolicy = "check-in";

    /// <summary>The named policy on queueing a test notification message (feature 012 FR-1220, <c>Notifications:TestMessagesPerMinute</c> per user per minute).</summary>
    public const string NotificationTestPolicy = "notification-test";

    public static IServiceCollection AddApiRateLimiting(this IServiceCollection services)
    {
        services.AddOptions<RateLimitingOptions>().BindConfiguration(RateLimitingOptions.SectionName).ValidateOnStart();
        services.AddSingleton<IValidateOptions<RateLimitingOptions>, RateLimitingOptionsValidator>();

        services.AddRateLimiter(_ => { });
        services.AddOptions<RateLimiterOptions>()
            .Configure<IOptions<RateLimitingOptions>, IOptions<NotificationOptions>>((limiter, settings, notifications) =>
            {
                var authenticated = WindowOptions(settings.Value.Authenticated);
                var anonymous = WindowOptions(settings.Value.Anonymous);

                limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
                limiter.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                    context.RequestServices.GetRequiredService<CurrentUser>() is { IsSet: true } user
                        ? RateLimitPartition.GetFixedWindowLimiter($"user:{user.UserId}", _ => authenticated)
                        : RateLimitPartition.GetFixedWindowLimiter($"ip:{context.Connection.RemoteIpAddress?.ToString() ?? "unknown"}", _ => anonymous));
                limiter.OnRejected = (rejected, _) => WriteRejectionAsync(rejected, settings.Value);

                // Per signed-in user; a request without one gets no purchase limit, so it reaches its 401 (the global
                // per-address limit still applies).
                var purchase = WindowOptions(settings.Value.Purchase);
                limiter.AddPolicy(PurchasePolicy, context =>
                    context.RequestServices.GetRequiredService<CurrentUser>() is { IsSet: true } user
                        ? RateLimitPartition.GetFixedWindowLimiter($"user:{user.UserId}", _ => purchase)
                        : RateLimitPartition.GetNoLimiter("anonymous"));

                // The same shape for check-in: per signed-in staff member, and set high for a busy entrance.
                var checkIn = WindowOptions(settings.Value.CheckIn);
                limiter.AddPolicy(CheckInPolicy, context =>
                    context.RequestServices.GetRequiredService<CurrentUser>() is { IsSet: true } user
                        ? RateLimitPartition.GetFixedWindowLimiter($"user:{user.UserId}", _ => checkIn)
                        : RateLimitPartition.GetNoLimiter("anonymous"));

                // Test notification messages: per signed-in user, the permit count from the Notifications settings, a one-minute window.
                var notificationTest = new FixedWindowRateLimiterOptions
                {
                    PermitLimit = Math.Max(1, notifications.Value.TestMessagesPerMinute),
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                    AutoReplenishment = true,
                };
                limiter.AddPolicy(NotificationTestPolicy, context =>
                    context.RequestServices.GetRequiredService<CurrentUser>() is { IsSet: true } user
                        ? RateLimitPartition.GetFixedWindowLimiter($"user:{user.UserId}", _ => notificationTest)
                        : RateLimitPartition.GetNoLimiter("anonymous"));
            });

        return services;
    }

    private static FixedWindowRateLimiterOptions WindowOptions(RateLimitWindow window) => new()
    {
        PermitLimit = window.PermitLimit,
        Window = TimeSpan.FromSeconds(window.WindowSeconds),
        QueueLimit = 0,
        AutoReplenishment = true,
    };

    /// <summary>429 with <c>Retry-After</c> in whole seconds and the standard ProblemDetails body (FR-120, API-06).</summary>
    private static async ValueTask WriteRejectionAsync(OnRejectedContext rejected, RateLimitingOptions settings)
    {
        var http = rejected.HttpContext;
        var fallback = http.RequestServices.GetRequiredService<CurrentUser>().IsSet
            ? settings.Authenticated.WindowSeconds
            : settings.Anonymous.WindowSeconds;
        var seconds = rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter)
            ? Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds))
            : fallback;

        http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        http.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);

        var problems = http.RequestServices.GetRequiredService<IProblemDetailsService>();
        await problems.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = http,
            ProblemDetails =
            {
                Status = StatusCodes.Status429TooManyRequests,
                Type = TooManyRequestsType,
                Title = "Too many requests",
                Detail = $"Rate limit exceeded. Retry after {seconds} seconds.",
            },
        });
    }
}
