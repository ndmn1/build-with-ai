using Acme.Ticketing.Infrastructure.Persistence;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using static Acme.Ticketing.IntegrationTests.Infrastructure.OrderTestHelpers;

namespace Acme.Ticketing.IntegrationTests.Persistence;

/// <summary>Feature 006 <c>AddCheckIns</c>: additive and backward compatible, with the names the contracts promise (T007, DAT-03, DAT-05).</summary>
public sealed class CheckInMigrationTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string AddBackgroundJobs = "20261204180409_AddBackgroundJobs";
    private const string AddCheckIns = "20261204202319_AddCheckIns";

    [Fact]
    public async Task Upgrading_feature_005_data_keeps_every_existing_row_unchanged_and_adds_only_the_check_ins_table()
    {
        var connectionString = await CreateEmptyDatabaseAsync();
        await using (var db = PostgresFixture.CreateDbContext(connectionString, Guid.Empty))
        {
            await db.GetService<IMigrator>().MigrateAsync(AddBackgroundJobs);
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
        var rowsBefore = await ReadRowsAsync(connectionString);
        var columnsBefore = await ReadColumnsAsync(connectionString);
        var tablesBefore = await ReadTablesAsync(connectionString);

        await MigrateToCheckInsAsync(connectionString);

        (await ReadRowsAsync(connectionString)).ShouldBe(rowsBefore);
        (await ReadColumnsAsync(connectionString)).ShouldBe(columnsBefore);
        (await ReadTablesAsync(connectionString)).Except(tablesBefore).ShouldBe(["check_ins"]);
        (await ScalarAsync<long>(connectionString, "SELECT count(*) FROM check_ins")).ShouldBe(0);
    }

    [Fact]
    public async Task The_migration_creates_the_check_ins_table_with_its_keys_indexes_and_the_append_only_trigger()
    {
        await using var connection = new NpgsqlConnection(factory.ConnectionString);
        await connection.OpenAsync();
        var constraints = await QueryAsync(
            connection,
            "SELECT conname, pg_get_constraintdef(oid), confdeltype::text FROM pg_constraint WHERE conrelid = 'check_ins'::regclass",
            r => (Name: r.GetString(0), Definition: r.GetString(1), OnDelete: r.GetString(2)));
        var indexes = await QueryAsync(
            connection,
            "SELECT indexname, indexdef FROM pg_indexes WHERE tablename = 'check_ins'",
            r => (Name: r.GetString(0), Definition: r.GetString(1)));
        var triggers = await QueryAsync(
            connection,
            "SELECT tgname, pg_get_triggerdef(oid) FROM pg_trigger WHERE tgrelid = 'check_ins'::regclass AND NOT tgisinternal",
            r => (Name: r.GetString(0), Definition: r.GetString(1)));

        constraints.Select(c => c.Name).ShouldContain("pk_check_ins");
        constraints.Single(c => c.Name == "fk_check_ins_organizers_tenant_id").OnDelete.ShouldBe("r");
        constraints.Single(c => c.Name == "fk_check_ins_events_event_id").OnDelete.ShouldBe("r");
        constraints.Single(c => c.Name == "fk_check_ins_tickets_ticket_id").OnDelete.ShouldBe("r");
        constraints.Single(c => c.Name == "fk_check_ins_ticket_types_ticket_type_id").OnDelete.ShouldBe("n");
        constraints.Single(c => c.Name == "ck_check_ins_gate_not_blank").Definition.ShouldContain("gate IS NULL");
        constraints.Select(c => c.Name).ShouldContain("ck_check_ins_staff_id_not_blank");

        var unique = indexes.Single(i => i.Name == "ux_check_ins_ticket_id").Definition;
        unique.ShouldContain("UNIQUE");
        unique.ShouldContain("(ticket_id)");
        var history = indexes.Single(i => i.Name == "ix_check_ins_tenant_id_event_id_checked_in_at_id").Definition;
        history.ShouldContain("(tenant_id, event_id, checked_in_at DESC, id DESC)");

        var trigger = triggers.ShouldHaveSingleItem();
        trigger.Name.ShouldBe("check_ins_append_only");
        trigger.Definition.ShouldContain("BEFORE DELETE OR UPDATE");
        trigger.Definition.ShouldContain("FOR EACH ROW");
    }

    [Fact]
    public async Task The_down_migration_removes_the_table_the_trigger_and_the_function_and_nothing_else()
    {
        var connectionString = await CreateEmptyDatabaseAsync();
        await MigrateToCheckInsAsync(connectionString);
        var tablesWith = await ReadTablesAsync(connectionString);

        await using (var db = PostgresFixture.CreateDbContext(connectionString, Guid.Empty))
        {
            await db.GetService<IMigrator>().MigrateAsync(AddBackgroundJobs);
        }

        var tablesWithout = await ReadTablesAsync(connectionString);
        tablesWith.Except(tablesWithout).ShouldBe(["check_ins"]);
        tablesWithout.Except(tablesWith).ShouldBeEmpty();
        (await ScalarAsync<long>(connectionString, "SELECT count(*) FROM pg_proc WHERE proname = 'check_ins_block_change'")).ShouldBe(0);
    }

    /// <summary>The state this feature delivered: later features add their own migrations, which their own tests cover.</summary>
    private static async Task MigrateToCheckInsAsync(string connectionString)
    {
        await using var db = PostgresFixture.CreateDbContext(connectionString, Guid.Empty);
        await db.GetService<IMigrator>().MigrateAsync(AddCheckIns);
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
        foreach (var table in new[] { "orders", "order_lines", "payments", "tickets", "idempotency_records", "events", "ticket_types", "organizers", "job_leases" })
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
            WHERE table_schema = 'public' AND table_name <> 'check_ins' AND table_name <> '__EFMigrationsHistory'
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
