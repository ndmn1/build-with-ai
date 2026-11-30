using Acme.Ticketing.Application.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Api.Security;

/// <summary>The caller's roles grant <see cref="Permission"/> (FR-110, FR-111; research R27).</summary>
public sealed class PermissionRequirement(string permission) : IAuthorizationRequirement
{
    public string Permission { get; } = permission;
}

/// <summary>
/// Maps the role claims to permissions through <see cref="RolePermissions"/>. Role-agnostic about where the
/// permission comes from, so a scope-based handler for service clients can sit next to it later (SEC-03).
/// </summary>
public sealed class PermissionHandler(IOptions<IdentityOptions> options) : AuthorizationHandler<PermissionRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(requirement);

        var roles = context.User.FindAll(options.Value.Claims.Roles).Select(c => c.Value);
        if (RolePermissions.For(roles).Contains(requirement.Permission))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}
