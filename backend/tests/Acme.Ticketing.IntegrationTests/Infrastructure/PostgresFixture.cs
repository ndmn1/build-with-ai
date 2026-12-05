using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Infrastructure.Options;
using Acme.Ticketing.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;
using Testcontainers.Redis;

namespace Acme.Ticketing.IntegrationTests.Infrastructure;

/// <summary>One PostgreSQL 18 container and one Redis container per test run; the database is migrated once on start.</summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    public const string Image = "postgres:18";

    public const string RedisImage = "redis:8";

    // The purchase concurrency tests run 200 requests at once, each on its own connection; the default limit of 100 would
    // make them depend on how many idle pooled connections earlier tests left behind.
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder(Image).WithCommand("-c", "max_connections=400").Build();

    private readonly RedisContainer _redis = new RedisBuilder(RedisImage).WithLogger(Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance).Build();

    /// <summary>Set once the container is ready, for class fixtures that the runner creates without arguments.</summary>
    public static PostgresFixture Current { get; private set; } = null!;

    public string ConnectionString => _container.GetConnectionString();

    /// <summary>The shared Redis container's address, <c>host:port</c> (no password). Used by the cache modes and the fault proxy (feature 011).</summary>
    public string RedisConnectionString => _redis.GetConnectionString();

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(_container.StartAsync(), _redis.StartAsync());
        await MigrateAsync(ConnectionString);
        Current = this;
    }

    public async ValueTask DisposeAsync()
    {
        await _container.DisposeAsync();
        await _redis.DisposeAsync();
    }

    /// <summary>Runs <c>redis-cli</c> in the container and returns what it printed.</summary>
    public async Task<string> RedisCliAsync(params string[] arguments)
    {
        var result = await _redis.ExecAsync(["redis-cli", .. arguments]);
        return result.Stdout.Trim();
    }

    /// <summary>Empties Redis, because tests reuse IDs and a kept answer of one test must never be seen by the next (research R110).</summary>
    public async Task FlushRedisAsync()
    {
        var result = await _redis.ExecAsync(["redis-cli", "FLUSHALL"]);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException("Flushing the test Redis failed: " + result.Stderr);
        }
    }

    public static async Task MigrateAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        await using var db = CreateDbContext(connectionString, Guid.Empty);
        await db.Database.MigrateAsync(cancellationToken);
    }

    /// <summary>A context outside the app, for arranging and inspecting rows directly.</summary>
    public static TicketingDbContext CreateDbContext(string connectionString, Guid tenantId)
    {
        var builder = new DbContextOptionsBuilder<TicketingDbContext>();
        builder.UseConfiguredProvider(new DatabaseOptions { ConnectionString = connectionString });
        return new TicketingDbContext(builder.Options, new FixedTenant(tenantId));
    }

    private sealed class FixedTenant(Guid tenantId) : ITenantContext
    {
        public Guid TenantId => tenantId;

        public bool HasTenant => tenantId != Guid.Empty;
    }
}
