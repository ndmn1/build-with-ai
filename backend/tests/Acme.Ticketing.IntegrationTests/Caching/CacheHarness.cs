using Acme.Ticketing.Application.Caching;
using Acme.Ticketing.Infrastructure.Caching;
using Acme.Ticketing.Infrastructure.Resilience;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.IntegrationTests.Caching;

/// <summary>An epoch store in memory that can be told to fail, for the guard, epoch and adapter tests.</summary>
public sealed class FakeEpochStore : ICacheEpochStore
{
    private long _value;

    public bool Failing { get; set; }

    public int Reads { get; private set; }

    public int Raises { get; private set; }

    public long Value => Volatile.Read(ref _value);

    public Task<long> ReadAsync(CancellationToken cancellationToken)
    {
        Reads++;
        return Failing ? Task.FromException<long>(new InvalidOperationException("database down")) : Task.FromResult(Value);
    }

    public Task<long> RaiseAsync(CancellationToken cancellationToken)
    {
        Raises++;
        return Failing ? Task.FromException<long>(new InvalidOperationException("database down")) : Task.FromResult(Interlocked.Increment(ref _value));
    }
}

/// <summary>
/// The Redis adapter with every piece built by hand: options, clock, breaker, guard, epoch (over a fake store) and connection. The services
/// provider is empty, so no correlation ID is known.
/// </summary>
public sealed class CacheHarness : IAsyncDisposable
{
    public CacheHarness(string connectionString, TimeProvider? clock = null, Action<CacheOptions>? configure = null, FakeEpochStore? store = null)
    {
        Clock = clock ?? TimeProvider.System;
        Settings = new CacheOptions { Enabled = true };
        configure?.Invoke(Settings);
        var options = Options.Create(Settings);
        Store = store ?? new FakeEpochStore();
        Breaker = new CircuitBreaker(options, Clock);
        Epoch = new CacheEpoch(Store, options, Clock);
        Limiter = new LogRateLimiter(Clock);
        Guard = new CacheGuard(Breaker, Epoch, options, Clock, Limiter, NullLogger<CacheGuard>.Instance);
        Connection = new RedisConnection(Options.Create(new RedisOptions { ConnectionString = connectionString }), options);
        Cache = new RedisReadCache(Connection, Guard, Epoch, Limiter, NullLogger<RedisReadCache>.Instance, new ServiceCollection().BuildServiceProvider());
    }

    public TimeProvider Clock { get; }

    public CacheOptions Settings { get; }

    public FakeEpochStore Store { get; }

    public CircuitBreaker Breaker { get; }

    public CacheEpoch Epoch { get; }

    public LogRateLimiter Limiter { get; }

    public CacheGuard Guard { get; }

    public RedisConnection Connection { get; }

    public RedisReadCache Cache { get; }

    public static async Task<CacheHarness> StartAsync(string connectionString, TimeProvider? clock = null, Action<CacheOptions>? configure = null, FakeEpochStore? store = null)
    {
        var harness = new CacheHarness(connectionString, clock, configure, store);
        await harness.Connection.StartAsync();
        return harness;
    }

    public async ValueTask DisposeAsync()
    {
        Epoch.Dispose();
        await Connection.DisposeAsync();
    }
}
