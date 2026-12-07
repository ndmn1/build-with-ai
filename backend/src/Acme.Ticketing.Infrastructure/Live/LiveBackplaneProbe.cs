using Acme.Ticketing.Application.Live;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Acme.Ticketing.Infrastructure.Live;

/// <summary>
/// Answers whether the Redis backplane can be reached, from a connection of its own that reconnects by itself (it never takes part in
/// sending; the hub has its own). Created lazily and never blocking: the first answer waits at most the connect timeout, later ones read
/// the connection's state. True when there is no Redis backplane. The connection string is never logged or put in a message.
/// </summary>
public sealed class LiveBackplaneProbe(IOptions<LiveOptions> options) : ILiveBackplaneProbe, IDisposable
{
    private readonly object _lock = new();
    private Task<ConnectionMultiplexer?>? _connecting;

    public async ValueTask<bool> IsReachableAsync(CancellationToken cancellationToken)
    {
        var live = options.Value;
        if (!live.Enabled || !live.Backplane.IsRedis)
        {
            return true;
        }

        var multiplexer = await Connect(live.Backplane.ConnectionString!).WaitAsync(cancellationToken);
        return multiplexer is { IsConnected: true };
    }

    /// <summary>Starts the connection now, so the first update does not pay for it.</summary>
    public void Warm()
    {
        var live = options.Value;
        if (live.Enabled && live.Backplane.IsRedis)
        {
            _ = Connect(live.Backplane.ConnectionString!);
        }
    }

    public void Dispose()
    {
        if (_connecting is { IsCompletedSuccessfully: true } done)
        {
            done.Result?.Dispose();
        }
    }

    private Task<ConnectionMultiplexer?> Connect(string connectionString)
    {
        lock (_lock)
        {
            return _connecting ??= ConnectAsync(connectionString);
        }
    }

    private static async Task<ConnectionMultiplexer?> ConnectAsync(string connectionString)
    {
        try
        {
            var configuration = ConfigurationOptions.Parse(connectionString);
            configuration.AbortOnConnectFail = false;
            configuration.ConnectTimeout = 1500;
            configuration.ConnectRetry = 1;
            return await ConnectionMultiplexer.ConnectAsync(configuration);
        }
#pragma warning disable CA1031 // An unusable connection string or a failed connect means "not reachable", never an exception.
        catch (Exception)
#pragma warning restore CA1031
        {
            return null;
        }
    }
}
