using Acme.Ticketing.Infrastructure.Persistence;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using static Acme.Ticketing.IntegrationTests.Infrastructure.OrderTestHelpers;

namespace Acme.Ticketing.IntegrationTests.Persistence;

/// <summary>Feature 012 <c>AddMessagingNotificationsLive</c>: additive, nine tables, nothing else changes (T012, DAT-03, DAT-05).</summary>
public sealed class MessagingMigrationTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string AddCacheEpoch = "20261205145610_AddCacheEpoch";

    private static readonly string[] NewTables =
    [
        "alert_preferences",
        "alert_subscriptions",
        "consumed_messages",
        "dead_events",
        "notification_daily_counts",
        "notification_messages",
        "notification_settings",
        "outbox_messages",
        "sold_out_marks",
    ];

    [Fact]
    public async Task Upgrading_feature_011_data_keeps_every_existing_row_and_column_and_adds_only_the_nine_tables()
    {
        var connectionString = await CreateEmptyDatabaseAsync();
        await MigrateToAsync(connectionString, AddCacheEpoch);
        await TestData.InsertOrganizerAsync(connectionString, ApiFactory.DefaultTenantId, "Default organizer");
        var eventId = await TestData.InsertEventAsync(connectionString);
        var typeId = await TestData.InsertTicketTypeAsync(connectionString, eventId);
        await InsertOrderAsync(connectionString, ApiFactory.DefaultTenantId, eventId, "a1", "paid", [new LineSpec(typeId, 2)], payments: [new PaymentSpec()], tickets: true);
        var rowsBefore = await ReadRowsAsync(connectionString);
        var columnsBefore = await ReadColumnsAsync(connectionString);
        var tablesBefore = await ReadTablesAsync(connectionString);

        await PostgresFixture.MigrateAsync(connectionString);

        (await ReadRowsAsync(connectionString)).ShouldBe(rowsBefore);
        (await ReadColumnsAsync(connectionString)).Where(c => !NewTables.Any(t => c.StartsWith(t + ".", StringComparison.Ordinal))).ShouldBe(columnsBefore);
        (await ReadTablesAsync(connectionString)).Except(tablesBefore).Order().ShouldBe(NewTables);
    }

    [Fact]
    public async Task The_down_migration_removes_the_nine_tables_and_nothing_else()
    {
        var connectionString = await CreateEmptyDatabaseAsync();
        await PostgresFixture.MigrateAsync(connectionString);
        var tablesWith = await ReadTablesAsync(connectionString);

        await MigrateToAsync(connectionString, AddCacheEpoch);

        var tablesWithout = await ReadTablesAsync(connectionString);
        tablesWith.Except(tablesWithout).Order().ShouldBe(NewTables);
        tablesWithout.Except(tablesWith).ShouldBeEmpty();
    }

    [Fact]
    public async Task The_nine_tables_have_their_keys()
    {
        var keys = await ReadAsync(
            "SELECT conrelid::regclass::text || ':' || conname || ':' || pg_get_constraintdef(oid) FROM pg_constraint WHERE contype = 'p' AND conrelid::regclass::text = ANY(@t)");

        keys.ShouldContain(k => k.Contains("outbox_messages:pk_outbox_messages:PRIMARY KEY (id)"));
        keys.ShouldContain(k => k.Contains("consumed_messages:pk_consumed_messages:PRIMARY KEY (consumer, message_id)"));
        keys.ShouldContain(k => k.Contains("dead_events:pk_dead_events:PRIMARY KEY (id)"));
        keys.ShouldContain(k => k.Contains("alert_subscriptions:pk_alert_subscriptions:PRIMARY KEY (alert_preference_id, kind, channel)"));
        keys.ShouldContain(k => k.Contains("notification_daily_counts:pk_notification_daily_counts:PRIMARY KEY (tenant_id, day)"));
        keys.ShouldContain(k => k.Contains("sold_out_marks:pk_sold_out_marks:PRIMARY KEY (tenant_id, ticket_type_id)"));
        keys.Count.ShouldBe(NewTables.Length);
    }

    [Fact]
    public async Task The_indexes_are_unique_partial_or_expression_as_the_data_model_says()
    {
        var indexes = await ReadAsync(
            "SELECT tablename || '|' || indexname || '|' || indexdef FROM pg_indexes WHERE schemaname = 'public' AND tablename = ANY(@t)");

        string Index(string name) => indexes.Single(i => i.Split('|')[1] == name).Split('|')[2];

        Index("ix_outbox_unpublished").ShouldContain("WHERE (published_at IS NULL)");
        Index("ix_outbox_published").ShouldContain("WHERE (published_at IS NOT NULL)");
        Index("ix_consumed_processed").ShouldContain("(processed_at)");
        Index("ux_dead_events_consumer_message_id").ShouldContain("UNIQUE INDEX");
        Index("ux_dead_events_consumer_message_id").ShouldContain("(consumer, message_id)");
        Index("ix_dead_events_replay_pending").ShouldContain("replay_requested_at IS NOT NULL");
        Index("ix_notification_due").ShouldContain("status");
        Index("ix_notification_tenant_created").ShouldContain("created_at DESC");
        Index("ux_notification_settings_tenant_id").ShouldContain("UNIQUE INDEX");
        Index("ux_alert_preferences_tenant_id_user_id").ShouldContain("UNIQUE INDEX");
        var plan = Index("ux_notification_messages_plan");
        plan.ShouldContain("UNIQUE INDEX");
        plan.ShouldContain("COALESCE(event_message_id, id)");
        plan.ShouldContain("dedupe_key");
    }

    [Fact]
    public async Task A_payload_over_8_kb_is_refused_and_one_of_8_kb_is_kept()
    {
        var tenant = ApiFactory.DefaultTenantId;
        await ExecuteAsync(factory.ConnectionString, Insert(tenant, new string('x', 8192)));
        await Should.ThrowAsync<PostgresException>(() => ExecuteAsync(factory.ConnectionString, Insert(tenant, new string('x', 8193))));

        static string Insert(Guid tenant, string payload) =>
            $"INSERT INTO outbox_messages (id, tenant_id, type, version, occurred_at, correlation_id, payload, attempts) VALUES ('{Guid.CreateVersion7()}', '{tenant}', 'order.paid', 1, now(), 'c', '{payload}', 0)";
    }

    [Fact]
    public async Task Planning_the_same_event_twice_is_refused_and_a_test_message_is_unique_by_its_own_id()
    {
        var tenant = ApiFactory.DefaultTenantId;
        var message = Guid.CreateVersion7();
        var first = Message(tenant, message, "k1");
        await ExecuteAsync(factory.ConnectionString, first);
        await Should.ThrowAsync<PostgresException>(() => ExecuteAsync(factory.ConnectionString, Message(tenant, message, "k1")));
        await ExecuteAsync(factory.ConnectionString, Message(tenant, message, "k2"));

        // Test messages have no event message id: two rows with the same dedupe key are different messages.
        await ExecuteAsync(factory.ConnectionString, Message(tenant, null, "t"));
        await ExecuteAsync(factory.ConnectionString, Message(tenant, null, "t"));

        static string Message(Guid tenant, Guid? eventMessage, string key) =>
            "INSERT INTO notification_messages (id, tenant_id, event_message_id, kind, channel, recipient_kind, recipient_ref, recipient_masked, dedupe_key, status, attempts, next_attempt_at, created_at, updated_at, expires_at) " +
            $"VALUES ('{Guid.CreateVersion7()}', '{tenant}', {(eventMessage is null ? "NULL" : $"'{eventMessage}'")}, 'order-paid', 'email', 'attendee', 'r', 'a***@b***.c', '{key}', 'queued', 0, now(), now(), now(), now())";
    }

    [Fact]
    public async Task A_dead_event_is_unique_per_consumer_and_message()
    {
        var message = Guid.CreateVersion7();
        string Dead() =>
            $"INSERT INTO dead_events (id, tenant_id, consumer, message_id, type, reason, attempts, dead_at) VALUES ('{Guid.CreateVersion7()}', '{ApiFactory.DefaultTenantId}', 'notifications', '{message}', 'order.paid', 'attempts-exhausted', 5, now())";

        await ExecuteAsync(factory.ConnectionString, Dead());
        await Should.ThrowAsync<PostgresException>(() => ExecuteAsync(factory.ConnectionString, Dead()));
    }

    [Fact]
    public async Task The_model_has_no_pending_changes()
    {
        await using var db = PostgresFixture.CreateDbContext(factory.ConnectionString, Guid.Empty);
        db.GetService<IMigrationsAssembly>().ModelSnapshot.ShouldNotBeNull();
        db.Database.HasPendingModelChanges().ShouldBeFalse();
    }

    private async Task<List<string>> ReadAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(factory.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("t", NewTables);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync())
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    private async Task<string> CreateEmptyDatabaseAsync()
    {
        var name = $"migration_messaging_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(factory.ConnectionString))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {name}", admin);
            await create.ExecuteNonQueryAsync();
        }

        return new NpgsqlConnectionStringBuilder(factory.ConnectionString) { Database = name }.ConnectionString;
    }

    private static async Task MigrateToAsync(string connectionString, string migration)
    {
        await using var db = PostgresFixture.CreateDbContext(connectionString, Guid.Empty);
        await db.GetService<IMigrator>().MigrateAsync(migration);
    }

    private static async Task<List<string>> ReadRowsAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        var rows = new List<string>();
        foreach (var table in new[] { "orders", "order_lines", "payments", "tickets", "idempotency_records", "events", "ticket_types", "organizers", "job_leases", "check_ins", "cache_epoch" })
        {
            await using var command = new NpgsqlCommand($"SELECT row_to_json(t)::jsonb::text FROM {table} t ORDER BY 1", connection);
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                rows.Add(reader.GetString(0));
            }
        }

        return rows;
    }

    private static async Task<List<string>> ReadColumnsAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT table_name || '.' || column_name || ':' || data_type || ':' || is_nullable FROM information_schema.columns WHERE table_schema = 'public' AND table_name <> '__EFMigrationsHistory' ORDER BY 1",
            connection);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync())
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    private static async Task<List<string>> ReadTablesAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT table_name FROM information_schema.tables WHERE table_schema = 'public' ORDER BY 1", connection);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync())
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }
}
