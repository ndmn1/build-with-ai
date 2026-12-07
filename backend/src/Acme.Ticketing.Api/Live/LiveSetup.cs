using Acme.Ticketing.Api.Infrastructure;
using Acme.Ticketing.Api.Security;
using Acme.Ticketing.Application.Live;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Protocol;
using Microsoft.AspNetCore.SignalR.StackExchangeRedis;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Acme.Ticketing.Api.Live;

/// <summary>
/// Live updates in the Api (feature 012, INT-07, CB-03): the SignalR services, the hub's options from <c>Live:*</c>, the policy that makes a
/// subscription need what the data needs (signed in, an active organizer, at least one live permission), the optional query-string token, and
/// the Redis backplane. Like the other capabilities, nothing reads a setting while the service graph is built: everything below decides at run
/// time from the validated <see cref="LiveOptions"/>, so a host that adds its settings late gets what it asked for. The hub route exists only
/// while <c>Live:Enabled</c>; while it is off the same path answers 503 <c>live-updates-unavailable</c> (FR-1231).
/// </summary>
public static class LiveSetup
{
    public const string Path = "/api/v1/live";

    public const string Policy = "live";

    /// <summary>The fixed channel prefix of the backplane; it shares no key or setting with the read cache.</summary>
    public const string ChannelPrefix = "acme-live";

    public static IServiceCollection AddApiLive(this IServiceCollection services)
    {
        services.AddSignalR();
        services.AddSingleton<LiveConnectionTracker>();
        services.AddSingleton<LiveLogLimiter>();
        services.AddSingleton<ILiveSender, LiveSender>();
        services.AddOptions<HubOptions<LiveHub>>().Configure<IOptions<LiveOptions>>((hub, live) =>
        {
            hub.KeepAliveInterval = TimeSpan.FromSeconds(live.Value.KeepAliveSeconds);
            hub.ClientTimeoutInterval = TimeSpan.FromSeconds(live.Value.ClientTimeoutSeconds);
            hub.MaximumReceiveMessageSize = Math.Max(1024, live.Value.BufferBytes);
            hub.EnableDetailedErrors = false;
        });

        // The Redis backplane when Live:Backplane:Provider is Redis, the in-process one otherwise (a single copy; logged at start).
        services.AddSingleton<HubLifetimeManager<LiveHub>>(sp =>
        {
            var live = sp.GetRequiredService<IOptions<LiveOptions>>().Value;
            if (!live.Enabled || !live.Backplane.IsRedis)
            {
                return ActivatorUtilities.CreateInstance<DefaultHubLifetimeManager<LiveHub>>(sp);
            }

            var configuration = ConfigurationOptions.Parse(live.Backplane.ConnectionString!);
            configuration.AbortOnConnectFail = false;
            configuration.ConnectTimeout = 2000;
            configuration.ChannelPrefix = RedisChannel.Literal(ChannelPrefix);
            return ActivatorUtilities.CreateInstance<RedisHubLifetimeManager<LiveHub>>(sp, Microsoft.Extensions.Options.Options.Create(new RedisOptions { Configuration = configuration }));
        });

        // A subscription needs what the data needs: a signed-in user of an active organizer with a permission that gives at least one kind.
        services.AddAuthorizationBuilder().AddPolicy(Policy, policy => policy
            .RequireAuthenticatedUser()
            .AddRequirements(new AnyPermissionRequirement([.. LiveKinds.All.Select(k => k.Permission)]), new ActiveOrganizerRequirement()));

        // A browser WebSocket cannot send a header; the query-string token is accepted for this path only, and only when the setting allows it.
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme).PostConfigure<IOptions<LiveOptions>>((jwt, live) =>
        {
            jwt.Events ??= new JwtBearerEvents();
            var previous = jwt.Events.OnMessageReceived;
            jwt.Events.OnMessageReceived = async context =>
            {
                await previous(context);
                if (string.IsNullOrEmpty(context.Token)
                    && live.Value is { Enabled: true, AllowQueryStringToken: true }
                    && context.Request.Path.StartsWithSegments(Path, StringComparison.OrdinalIgnoreCase)
                    && context.Request.Query["access_token"] is { Count: 1 } token)
                {
                    context.Token = token[0];
                }
            };
        });
        return services;
    }

    public static WebApplication MapApiLive(this WebApplication app)
    {
        var live = app.Services.GetRequiredService<IOptions<LiveOptions>>().Value;
        if (!live.Enabled)
        {
            return app;
        }

        app.MapHub<LiveHub>(Path, options =>
        {
            options.CloseOnAuthenticationExpiration = true;
            options.ApplicationMaxBufferSize = live.BufferBytes;
            options.TransportMaxBufferSize = live.BufferBytes;
        }).RequireAuthorization(Policy).DisableRequestTimeout();
        return app;
    }

    /// <summary>
    /// While live updates are off, the hub path answers 503 <c>live-updates-unavailable</c> to a signed-in caller and 401 to an anonymous one, as
    /// every other route does. No hub route exists then (FR-1231). Placed after authorization.
    /// </summary>
    public static WebApplication UseApiLiveUnavailable(this WebApplication app)
    {
        if (app.Services.GetRequiredService<IOptions<LiveOptions>>().Value.Enabled)
        {
            return app;
        }

        app.UseWhen(
            context => context.Request.Path.StartsWithSegments(Path, StringComparison.OrdinalIgnoreCase),
            branch => branch.Run(async context =>
            {
                if (context.User.Identity?.IsAuthenticated != true)
                {
                    await context.ChallengeAsync();
                    return;
                }

                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                await context.RequestServices.GetRequiredService<IProblemDetailsService>().WriteAsync(new ProblemDetailsContext
                {
                    HttpContext = context,
                    ProblemDetails =
                    {
                        Type = ProblemTypes.LiveUpdatesUnavailable,
                        Title = "Live updates are not available",
                        Status = StatusCodes.Status503ServiceUnavailable,
                        Detail = "Live updates are switched off. Reload the screen to see current figures.",
                    },
                });
            }));
        return app;
    }
}
