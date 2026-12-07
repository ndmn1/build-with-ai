using Acme.Ticketing.Application.Live;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Api.Live;

/// <summary>
/// Hands updates to the hub (research R130 to R132, FR-1229). It addresses groups only, never waits on a subscriber beyond
/// <c>Live:SendTimeoutMilliseconds</c>, and turns every failure into a result, so an update can never fail the change that caused it. When a
/// group send times out, the organizer's local connections are probed with a tiny <c>resync</c> of their own: one that does not take it in time
/// is stalled and is aborted (dropped, not waited for), while the others learn that updates may have been missed. With the Redis backplane
/// known to be down nothing is tried: the update is dropped as <c>backplane</c>.
/// </summary>
public sealed class LiveSender(
    IHubContext<LiveHub> hub,
    LiveConnectionTracker tracker,
    ILiveBackplaneProbe probe,
    IOptions<LiveOptions> options,
    LiveLogLimiter limiter,
    ILogger<LiveSender> logger,
    TimeProvider clock) : ILiveSender
{
    public Task<LiveSendResult> SendAsync(LiveUpdate update, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);
        return DeliverAsync(update.TenantId, update.Kind, LiveKinds.Group(update.TenantId, update.Kind), update.Payload, cancellationToken);
    }

    public Task<LiveSendResult> SendResyncAsync(Guid tenantId, DateTimeOffset asOf, CancellationToken cancellationToken) =>
        DeliverAsync(tenantId, LiveKinds.Resync, LiveKinds.AllGroup(tenantId), new ResyncMessage(asOf), cancellationToken);

    private async Task<LiveSendResult> DeliverAsync(Guid tenantId, string kind, string group, object payload, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var timeout = TimeSpan.FromMilliseconds(settings.SendTimeoutMilliseconds);
        if (settings.Backplane.IsRedis && !await probe.IsReachableAsync(cancellationToken))
        {
            Drop(kind, "backplane");
            return LiveSendResult.Backplane;
        }

        var send = hub.Clients.Group(group).SendAsync(kind, payload, CancellationToken.None);
        try
        {
            await send.WaitAsync(timeout, clock, cancellationToken);
            return LiveSendResult.Sent;
        }
        catch (TimeoutException)
        {
            // The pending write stays with the stalled connection; it ends when that connection is aborted below.
            _ = send.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            var dropped = await DropStalledAsync(tenantId, timeout, cancellationToken);
            if (settings.Backplane.IsRedis && dropped == 0)
            {
                Drop(kind, "backplane");
                return LiveSendResult.Backplane;
            }

            Drop(kind, "timeout");
            return LiveSendResult.Timeout;
        }
#pragma warning disable CA1031 // Whatever the hub or the backplane throws is a dropped update, never an error of the caller.
        catch (Exception exception) when (exception is not OperationCanceledException)
#pragma warning restore CA1031
        {
            var reason = settings.Backplane.IsRedis ? "backplane" : "timeout";
            Drop(kind, reason);
            return settings.Backplane.IsRedis ? LiveSendResult.Backplane : LiveSendResult.Timeout;
        }
    }

    private async Task<int> DropStalledAsync(Guid tenantId, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var probes = tracker.ConnectionsOf(tenantId).Select(async id =>
        {
            try
            {
                await hub.Clients.Client(id).SendAsync(LiveKinds.Resync, new ResyncMessage(clock.GetUtcNow()), CancellationToken.None).WaitAsync(timeout, clock, cancellationToken);
                return false;
            }
            catch (TimeoutException)
            {
                tracker.Abort(id);
                return true;
            }
#pragma warning disable CA1031 // A connection that fails to take the probe is gone or going; the disconnect path removes it.
            catch (Exception exception) when (exception is not OperationCanceledException)
#pragma warning restore CA1031
            {
                return false;
            }
        });
        var results = await Task.WhenAll(probes);
        var dropped = results.Count(r => r);
        if (dropped > 0 && limiter.TryPass("stalled", out var suppressed))
        {
            LiveHubLog.SubscriberDropped(logger, (int)timeout.TotalMilliseconds, suppressed);
        }

        return dropped;
    }

    private void Drop(string kind, string reason)
    {
        if (reason == "backplane")
        {
            if (limiter.TryPass("backplane", out var suppressedBackplane))
            {
                LiveHubLog.BackplaneUnreachable(logger, suppressedBackplane);
            }

            return;
        }

        if (limiter.TryPass("drop:" + reason, out var suppressed))
        {
            LiveHubLog.UpdateDropped(logger, kind, reason, suppressed);
        }
    }
}

/// <summary>Payload of <c>resync</c>.</summary>
public sealed record ResyncMessage(DateTimeOffset AsOf);
