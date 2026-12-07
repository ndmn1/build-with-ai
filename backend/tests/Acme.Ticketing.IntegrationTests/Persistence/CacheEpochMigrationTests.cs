using Acme.Ticketing.Infrastructure.Persistence;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using static Acme.Ticketing.IntegrationTests.Infrastructure.OrderTestHelpers;

namespace Acme.Ticketing.IntegrationTests.Persistence;

/// <summary>Feature 011 <c>AddCacheEpoch</c>: additive, one row, nothing else changes (T040, DAT-03, DAT-05).</summary>
public sealed class CacheEpochMigrationTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string AddCheckIns = "20261204202319_AddCheckIns";

    private const string AddCacheEpoch = "20261205145610_AddCacheEpoch";

    [Fact]
    public async Task Upgrading_feature_006_data_keeps_every_existing_row_and_column_and_adds_only_cache_epoch()
    {
        var connectionString = await CreateEmptyDatabaseAsync();
        await using (var db = PostgresFixture.CreateDbContext(connectionString, Guid.Empty))
        {
            await db.GetService<IMigrator>().MigrateAsync(AddCheckIns);
        }

        await TestData.InsertOrganizerAsync(connectionString, ApiFactory.DefaultTenantId, "Default organizer");
        var eventId = await TestData.InsertEventAsync(connectionString);
        var typeId = await TestData.InsertTicketTypeAsync(connectionString, eventId);
        await InsertOrderAsync(connectionString, ApiFactory.DefaultTenantId, eventId, "a1", "paid", [new LineSpec(typeId, 2)], payments: [new PaymentSpec()], tickets: true);
        var rowsBefore = await ReadRowsAsync(connectionString);
        var columnsBefore = await ReadColumnsAsync(connectionString);
        var tablesBefore = await ReadTablesAsync(connectionString);

        await MigrateToAsync(connectionString, AddCacheEpoch);

        (await ReadRowsAsync(connectionString)).ShouldBe(rowsBefore);
        (await ReadColumnsAsync(connectionString)).ShouldBe(columnsBefore);
        (await ReadTablesAsync(connectionString)).Except(tablesBefore).ShouldBe(["cache_epoch"]);
        (await ScalarAsync<long>(connectionString, "SELECT epoch FROM cache_epoch WHERE id = 1")).ShouldBe(0);
        (await ScalarAsync<long>(connectionString, "SELECT count(*) FROM cache_epoch")).ShouldBe(1);
    }

    [Fact]
    public async Task The_table_has_its_primary_key_and_allows_only_the_row_with_id_1()
    {
        await using var connection = new NpgsqlConnection(factory.ConnectionString);
        await connection.OpenAsync();
        var constraints = await QueryAsync(
            connection,
            "SELECT conname, pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = 'cache_epoch'::regclass",
            r => (Name: r.GetString(0), Definition: r.GetString(1)));

        constraints.Select(c => c.Name).ShouldContain("pk_cache_epoch");
        constraints.Single(c => c.Name == "ck_cache_epoch_single_row").Definition.ShouldContain("id = 1");
        await Should.ThrowAsync<PostgresException>(() => ExecuteAsync(factory.ConnectionString, "INSERT INTO cache_epoch (id, epoch) VALUES (2, 0)"));
    }

    [Fact]
    public async Task The_down_migration_removes_cache_epoch_and_nothing_else()
    {
        var connectionString = await CreateEmptyDatabaseAsync();
        await MigrateToAsync(connectionString, AddCacheEpoch);
        var tablesWith = await ReadTablesAsync(connectionString);

        await using (var db = PostgresFixture.CreateDbContext(connectionString, Guid.Empty))
        {
            await db.GetService<IMigrator>().MigrateAsync(AddCheckIns);
        }

        var tablesWithout = await ReadTablesAsync(connectionString);
        tablesWith.Except(tablesWithout).ShouldBe(["cache_epoch"]);
        tablesWithout.Except(tablesWith).ShouldBeEmpty();
    }

    private static async Task MigrateToAsync(string connectionString, string migration)
    {
        await using var db = PostgresFixture.CreateDbContext(connectionString, Guid.Empty);
        await db.GetService<IMigrator>().MigrateAsync(migration);
    }

    private async Task<string> CreateEmptyDatabaseAsync()
    {
        var name = $"migration_cache_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(factory.ConnectionString))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {name}", admin);
            await create.ExecuteNonQueryAsync();
        }

        return new NpgsqlConnectionStringBuilder(factory.ConnectionString) { Database = name }.ConnectionString;
    }

    private static async Task<List<string>> ReadRowsAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        var rows = new List<string>();
        foreach (var table in new[] { "orders", "order_lines", "payments", "tickets", "idempotency_records", "events", "ticket_types", "organizers", "job_leases", "check_ins" })
        {
            rows.AddRange(await QueryAsync(connection, $"SELECT row_to_json(t)::jsonb::text FROM {table} t ORDER BY id", r => r.GetString(0)));
        }

        return rows;
    }

    private static async Task<List<string>> ReadColumnsAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        return await QueryAsync(
            connection,
            """
            SELECT table_name || '.' || column_name || ':' || data_type || ':' || is_nullable
            FROM information_schema.columns
            WHERE table_schema = 'public' AND table_name <> 'cache_epoch' AND table_name <> '__EFMigrationsHistory'
            ORDER BY table_name, column_name
            """,
            r => r.GetString(0));
    }

    private static async Task<List<string>> ReadTablesAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        return await QueryAsync(connection, "SELECT table_name FROM information_schema.tables WHERE table_schema = 'public' ORDER BY table_name", r => r.GetString(0));
    }

    private static async Task<List<T>> QueryAsync<T>(NpgsqlConnection connection, string sql, Func<NpgsqlDataReader, T> map)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<T>();
        while (await reader.ReadAsync())
        {
            rows.Add(map(reader));
        }

        return rows;
    }
}
