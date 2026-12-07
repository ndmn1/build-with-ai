using Acme.Ticketing.Api.Security;
using Acme.Ticketing.Application.Live;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Api.Live;

/// <summary>
/// The live updates hub at <c>/api/v1/live</c> (feature 012 contracts/live-hub.md, INT-07). It has no method a client can call: screens only
/// listen. On connect it reads the organizer, the user and the roles from the validated token, never from the URL, the query or a message,
/// and joins the connection to one group per update kind the roles may read (through <see cref="LiveKinds"/>, which is built on the one role
/// table) plus the organizer's <c>all</c> group. A connection over a limit of this copy is aborted at once.
/// </summary>
public sealed class LiveHub(
    LiveConnectionTracker tracker,
    IOptions<IdentityOptions> identity,
    TimeProvider clock,
    ILogger<LiveHub> logger,
    LiveLogLimiter limiter) : Hub
{
    public override async Task OnConnectedAsync()
    {
        var claims = identity.Value.Claims;
        var user = Context.User;
        var tenants = user?.FindAll(claims.Tenant).Select(c => c.Value).ToList() ?? [];
        var userId = user?.FindFirst(claims.UserId)?.Value;
        if (user is null || string.IsNullOrWhiteSpace(userId) || tenants.Count != 1 || !Guid.TryParse(tenants[0], out var tenantId) || tenantId == Guid.Empty)
        {
            Context.Abort();
            return;
        }

        if (!tracker.TryAdd(Context.ConnectionId, tenantId, userId, Context.Abort, out var refusal))
        {
            if (limiter.TryPass("refused:" + refusal, out var suppressed))
            {
                LiveHubLog.ConnectionRefused(logger, refusal!, suppressed);
            }

            Context.Abort();
            return;
        }

        foreach (var kind in LiveKinds.ForRoles(user.FindAll(claims.Roles).Select(c => c.Value)))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, LiveKinds.Group(tenantId, kind));
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, LiveKinds.AllGroup(tenantId));
        await Clients.Caller.SendAsync(LiveKinds.Connected, new ConnectedMessage(clock.GetUtcNow()));
        await base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        tracker.Remove(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}

/// <summary>Payload of <c>connected</c>.</summary>
public sealed record ConnectedMessage(DateTimeOffset ServerTime);
