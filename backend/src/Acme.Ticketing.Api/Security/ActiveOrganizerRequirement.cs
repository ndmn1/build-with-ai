using Acme.Ticketing.Application.Abstractions;
using Microsoft.AspNetCore.Authorization;

namespace Acme.Ticketing.Api.Security;

/// <summary>
/// The caller's organizer, from the validated tenant claim, is on the organizer list and active (FR-109).
/// Otherwise the request gets 403 before anything is read (FR-112).
/// </summary>
public sealed class ActiveOrganizerRequirement : IAuthorizationRequirement;

public sealed class ActiveOrganizerHandler(ITenantContext tenantContext, IOrganizerDirectory organizers)
    : AuthorizationHandler<ActiveOrganizerRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, ActiveOrganizerRequirement requirement)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!tenantContext.HasTenant)
        {
            return;
        }

        var cancellationToken = context.Resource is HttpContext http ? http.RequestAborted : CancellationToken.None;
        if (await organizers.IsActiveAsync(tenantContext.TenantId, cancellationToken))
        {
            context.Succeed(requirement);
        }
    }
}
