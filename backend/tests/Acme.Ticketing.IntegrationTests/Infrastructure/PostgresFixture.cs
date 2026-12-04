using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Infrastructure.Options;
using Acme.Ticketing.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;

namespace Acme.Ticketing.IntegrationTests.Infrastructure;

/// <summary>One PostgreSQL 18 container per test run, migrated once on start.</summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    public const string Image = "postgres:18";

    // The purchase concurrency tests run 200 requests at once, each on its own connection; the default limit of 100 would
    // make them depend on how many idle pooled connections earlier tests left behind.
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder(Image).WithCommand("-c", "max_connections=400").Build();

    /// <summary>Set once the container is ready, for class fixtures that the runner creates without arguments.</summary>
    public static PostgresFixture Current { get; private set; } = null!;

    public string ConnectionString => _container.GetConnectionString();

    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        await MigrateAsync(ConnectionString);
        Current = this;
    }

    public ValueTask DisposeAsync() => _container.DisposeAsync();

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
