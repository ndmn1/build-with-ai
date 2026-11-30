using Acme.Ticketing.Application.Identity;
using Acme.Ticketing.Domain.Audit;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Api.Security;

/// <summary>
/// Runs right after authentication. When the credential was valid, copies the user identifier and display
/// name claims into the scoped <see cref="CurrentUser"/>, and the tenant claim into the scoped
/// <see cref="TenantContext"/> when it holds exactly one non-empty GUID (research R25, R26, FR-107). It reads
/// only the validated principal: never headers, query, route, body or email claims. An anonymous or
/// rejected-credential request leaves both unset, so it acts as <c>system</c> for no organizer and is refused
/// by authorization.
/// </summary>
public sealed class RequestIdentityMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context, CurrentUser currentUser, TenantContext tenantContext, IOptions<IdentityOptions> options)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(currentUser);
        ArgumentNullException.ThrowIfNull(tenantContext);
        ArgumentNullException.ThrowIfNull(options);

        var user = context.User;
        if (user.Identity?.IsAuthenticated == true)
        {
            var claims = options.Value.Claims;
            var userId = user.FindFirst(claims.UserId)?.Value;
            if (!string.IsNullOrWhiteSpace(userId))
            {
                currentUser.Use(userId, AuditRecord.NormalizeActorName(user.FindFirst(claims.DisplayName)?.Value));
            }

            // Missing, repeated, empty or not a GUID: no organizer, so every organizer operation gets 403.
            var tenants = user.FindAll(claims.Tenant).Select(c => c.Value).ToList();
            if (tenants.Count == 1 && Guid.TryParse(tenants[0], out var tenantId) && tenantId != Guid.Empty)
            {
                tenantContext.Use(tenantId);
            }
        }

        return next(context);
    }
}
