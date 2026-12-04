using Acme.Ticketing.Application.Identity;
using Microsoft.AspNetCore.Authorization;

namespace Acme.Ticketing.Api.Security;

/// <summary>
/// Authorization policies (SEC-02, research R27). The fallback policy makes every endpoint without an explicit
/// policy or <c>[AllowAnonymous]</c> require a signed-in user (FR-101). Each permission has one policy, named
/// after it, that requires a signed-in user with the permission whose organizer is active (FR-109, FR-111).
/// Both are decided before the action runs, so a refusal precedes validation and data access (FR-112).
/// </summary>
public static class AuthorizationSetup
{
    public static IServiceCollection AddApiAuthorization(this IServiceCollection services)
    {
        services.AddSingleton<IAuthorizationHandler, PermissionHandler>();
        services.AddSingleton<IAuthorizationHandler, AnyPermissionHandler>();
        services.AddScoped<IAuthorizationHandler, ActiveOrganizerHandler>();

        var builder = services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
        foreach (var permission in Permissions.All)
        {
            builder.AddPolicy(permission, policy => policy
                .RequireAuthenticatedUser()
                .AddRequirements(new PermissionRequirement(permission), new ActiveOrganizerRequirement()));
        }

        // The ticket lookup accepts either check-in permission. A policy name only: it is not a permission, so the
        // role table stays exactly the two permissions of FR-516 (feature 006 research R87).
        builder.AddPolicy(Permissions.CheckInsLookup, policy => policy
            .RequireAuthenticatedUser()
            .AddRequirements(
                new AnyPermissionRequirement([Permissions.CheckInsWrite, Permissions.CheckInsRead]),
                new ActiveOrganizerRequirement()));

        return services;
    }
}
