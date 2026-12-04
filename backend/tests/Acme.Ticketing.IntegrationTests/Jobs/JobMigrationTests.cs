using Acme.Ticketing.Infrastructure.Persistence;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using static Acme.Ticketing.IntegrationTests.Infrastructure.OrderTestHelpers;

namespace Acme.Ticketing.IntegrationTests.Jobs;

/// <summary>Feature 005 <c>AddBackgroundJobs</c>: additive and backward compatible (T007, DAT-03, DAT-05).</summary>
public sealed class JobMigrationTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string AddOrdersAndPayments = "20261203165920_AddOrdersAndPayments";

    [Fact]
    public async Task Upgrading_feature_004_data_keeps_every_order_payment_ticket_and_idempotency_row_unchanged()
    {
        var connectionString = await CreateEmptyDatabaseAsync();
        await using (var db = PostgresFixture.CreateDbContext(connectionString, Guid.Empty))
        {
            await db.GetService<IMigrator>().MigrateAsync(AddOrdersAndPayments);
        }

        await TestData.InsertOrganizerAsync(connectionString, ApiFactory.DefaultTenantId, "Default organizer");
        var eventId = await TestData.InsertEventAsync(connectionString);
        var typeId = await TestData.InsertTicketTypeAsync(connectionString, eventId);
        await InsertOrderAsync(connectionString, ApiFactory.DefaultTenantId, eventId, "a1", "paid", [new LineSpec(typeId, 2)], payments: [new PaymentSpec()], tickets: true);
        await InsertOrderAsync(connectionString, ApiFactory.DefaultTenantId, eventId, "a2", "awaiting_payment", [new LineSpec(typeId, 1)], payments: [new PaymentSpec(Outcome: "unknown")]);
        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO idempotency_records (id, tenant_id, caller_id, key, fingerprint, state, lease_expires_at, expires_at, version, created_at, created_by, updated_at, updated_by)
            VALUES (gen_random_uuid(), '0193f1d2-0000-7000-8000-000000000001', 'a1', 'k1', '\x01', 'completed', now(), now() + interval '1 day', 1, now(), 'a1', now(), 'a1')
            """);
        var before = await ReadRowsAsync(connectionString);

        await PostgresFixture.MigrateAsync(connectionString);

        (await ReadRowsAsync(connectionString)).ShouldBe(before);
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        var tables = await QueryAsync(connection, "SELECT table_name FROM information_schema.tables WHERE table_name IN ('job_leases', 'job_item_failures')", r => r.GetString(0));
        tables.ShouldBe(["job_leases", "job_item_failures"], ignoreOrder: true);
    }

    [Fact]
    public async Task The_migration_creates_the_job_tables_with_their_constraints_and_the_two_partial_indexes()
    {
        await using var connection = new NpgsqlConnection(factory.ConnectionString);
        await connection.OpenAsync();
        var constraints = await QueryAsync(
            connection,
            """
            SELECT conname, pg_get_constraintdef(oid), confdeltype::text
            FROM pg_constraint
            WHERE conrelid IN ('job_leases'::regclass, 'job_item_failures'::regclass)
            """,
            r => (Name: r.GetString(0), Definition: r.GetString(1), OnDelete: r.GetString(2)));
        var indexes = await QueryAsync(
            connection,
            "SELECT indexname, indexdef FROM pg_indexes WHERE tablename IN ('job_leases', 'job_item_failures', 'orders', 'payments')",
            r => (Name: r.GetString(0), Definition: r.GetString(1)));

        constraints.Select(c => c.Name).ShouldContain("ck_job_leases_last_result_values");
        var results = constraints.Single(c => c.Name == "ck_job_leases_last_result_values").Definition;
        results.ShouldContain("success");
        results.ShouldContain("failed");
        results.ShouldContain("aborted");
        constraints.Single(c => c.Name == "ck_job_leases_consecutive_failures_range").Definition.ShouldContain(">= 0");
        constraints.Single(c => c.Name == "ck_job_item_failures_consecutive_failures_range").Definition.ShouldContain(">= 1");
        var tenantKey = constraints.Single(c => c.Name == "fk_job_item_failures_organizers_tenant_id");
        tenantKey.Definition.ShouldContain("REFERENCES organizers(id)");
        tenantKey.OnDelete.ShouldBe("r");
        constraints.Where(c => c.Definition.StartsWith("FOREIGN KEY", StringComparison.Ordinal)).Count().ShouldBe(1, "ItemId has no foreign key");

        var leaseName = indexes.Single(i => i.Name == "ux_job_leases_name").Definition;
        leaseName.ShouldContain("UNIQUE");
        leaseName.ShouldContain("(name)");
        var itemKey = indexes.Single(i => i.Name == "ux_job_item_failures_tenant_id_job_name_item_id").Definition;
        itemKey.ShouldContain("UNIQUE");
        itemKey.ShouldContain("(tenant_id, job_name, item_id)");
        var expiry = indexes.Single(i => i.Name == "ix_orders_hold_expires_at_awaiting").Definition;
        expiry.ShouldContain("(hold_expires_at, id)");
        expiry.ShouldContain("awaiting_payment");
        expiry.ShouldContain("is_deleted = false");
        var inFlight = indexes.Single(i => i.Name == "ix_payments_in_flight").Definition;
        inFlight.ShouldContain("(attempted_at, id)");
        inFlight.ShouldContain("pending");
        inFlight.ShouldContain("unknown");
    }

    private async Task<string> CreateEmptyDatabaseAsync()
    {
        var name = $"migration_check_{Guid.NewGuid():N}";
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
        foreach (var table in new[] { "orders", "order_lines", "payments", "tickets", "idempotency_records", "events", "ticket_types", "organizers" })
        {
            rows.AddRange(await QueryAsync(connection, $"SELECT row_to_json(t)::jsonb::text FROM {table} t ORDER BY id", r => r.GetString(0)));
        }

        return rows;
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
