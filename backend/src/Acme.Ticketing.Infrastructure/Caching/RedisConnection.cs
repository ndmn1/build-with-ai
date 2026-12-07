using Acme.Ticketing.Application.Caching;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Acme.Ticketing.Infrastructure.Caching;

/// <summary>
/// The one Redis connection, made on first use or at start and never in a request (research R103). <c>AbortOnConnectFail=false</c>
/// lets the service start without Redis; the connect and command timeouts come from the cache's operation limit.
/// </summary>
public sealed class RedisConnection(IOptions<RedisOptions> redis, IOptions<CacheOptions> cache) : IAsyncDisposable
{
    private readonly Lazy<Task<ConnectionMultiplexer>> _connect = new(() => ConnectAsync(redis.Value, cache.Value));

    /// <summary>Starts the connection and waits for the first attempt. Never throws.</summary>
    public async Task StartAsync()
    {
        try
        {
            await _connect.Value;
        }
        catch (Exception)
        {
            // the first calls report the failure through the guard
        }
    }

    /// <summary>The database, or an exception (turned into a fallback by the guard) while the connection is not ready.</summary>
    public IDatabase Database
    {
        get
        {
            var connect = _connect.Value;
            return connect.IsCompletedSuccessfully
                ? connect.Result.GetDatabase()
                : throw new InvalidOperationException("The cache connection is not ready.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_connect.IsValueCreated && _connect.Value.IsCompletedSuccessfully)
        {
            await _connect.Value.Result.DisposeAsync();
        }
    }

    private static Task<ConnectionMultiplexer> ConnectAsync(RedisOptions redis, CacheOptions cache)
    {
        var options = ConfigurationOptions.Parse(redis.ConnectionString ?? string.Empty);
        var limit = (int)cache.OperationTimeout.TotalMilliseconds;
        options.AbortOnConnectFail = false;
        options.ConnectTimeout = limit;
        options.SyncTimeout = limit;
        options.AsyncTimeout = limit;
        return ConnectionMultiplexer.ConnectAsync(options);
    }
}
