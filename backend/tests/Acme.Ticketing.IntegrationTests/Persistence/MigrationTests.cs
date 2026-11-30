using System.Net;
using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Identity;
using Acme.Ticketing.Domain.Events;
using Acme.Ticketing.Infrastructure.Persistence;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Acme.Ticketing.IntegrationTests.Persistence;

/// <summary>
/// DAT-03, DAT-05: the schema comes from migrations and constraint violations become conflicts.
/// Feature 002 (US2-6, SC-109, FR-124): upgrading feature 001 data registers every organizer and keeps every event.
/// </summary>
public sealed class MigrationTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    private const string InitialCreate = "20261129141951_InitialCreate";

    [Fact]
    public async Task Upgrading_feature_001_data_registers_every_organizer_and_keeps_every_event()
    {
        var connectionString = await CreateEmptyDatabaseAsync();
        await using (var db = PostgresFixture.CreateDbContext(connectionString, Guid.Empty))
        {
            await db.GetService<IMigrator>().MigrateAsync(InitialCreate);
        }

        // Feature 001 data: events of the configured default organizer and of an organizer that an
        // environment configured instead.
        var otherOrganizer = Guid.Parse("0193f1d2-0000-7000-8000-00000000abcd");
        var defaultEvent = await TestData.InsertEventAsync(connectionString, tenantId: ApiFactory.DefaultTenantId, title: "Default event");
        var otherEvent = await TestData.InsertEventAsync(connectionString, tenantId: otherOrganizer, title: "Other event");
        var deletedEvent = await TestData.InsertEventAsync(connectionString, tenantId: otherOrganizer, title: "Deleted", isDeleted: true);

        await PostgresFixture.MigrateAsync(connectionString);

        (await TestData.ReadOrganizerAsync(connectionString, ApiFactory.DefaultTenantId)).ShouldBe(("Default organizer", "Active"));
        (await TestData.ReadOrganizerAsync(connectionString, otherOrganizer)).ShouldBe(($"Organizer {otherOrganizer}", "Active"));
        (await TestData.CountOrganizersAsync(connectionString)).ShouldBe(2);
        (await TestData.CountEventsAsync(connectionString)).ShouldBe(3);
        (await TestData.ReadEventAsync(connectionString, deletedEvent))!.IsDeleted.ShouldBeTrue();

        // Each organizer's users still see their own events, and only those.
        await using (var upgraded = new ApiFactory(new ApiFactoryOptions { ConnectionString = connectionString }))
        {
            using var defaultAdmin = upgraded.CreateClient(TestTokens.For("ada", ApiFactory.DefaultTenantId, [TestTokens.OrganizerAdmin]));
            using var otherAdmin = upgraded.CreateClient(TestTokens.For("oli", otherOrganizer, [TestTokens.OrganizerAdmin]));

            (await defaultAdmin.GetAsync($"/api/v1/events/{defaultEvent}")).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await otherAdmin.GetAsync($"/api/v1/events/{otherEvent}")).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await defaultAdmin.GetAsync($"/api/v1/events/{otherEvent}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await otherAdmin.GetAsync($"/api/v1/events/{defaultEvent}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }

        // An organizer that owns events can't be removed.
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var delete = new NpgsqlCommand("DELETE FROM organizers WHERE id = @id", connection);
        delete.Parameters.AddWithValue("id", otherOrganizer);
        var failure = await Should.ThrowAsync<PostgresException>(() => delete.ExecuteNonQueryAsync());
        failure.SqlState.ShouldBe(PostgresErrorCodes.RestrictViolation);
        failure.ConstraintName.ShouldBe("fk_events_organizers_tenant_id");
    }

    [Fact]
    public async Task Migrations_create_the_organizer_and_audit_tables_with_their_keys()
    {
        var connectionString = await CreateEmptyDatabaseAsync();

        await PostgresFixture.MigrateAsync(connectionString);

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        var constraints = await QueryAsync(connection,
            "SELECT conname, pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid IN ('organizers'::regclass, 'audit_records'::regclass, 'events'::regclass)",
            r => (Name: r.GetString(0), Definition: r.GetString(1)));
        constraints.ShouldContain(c => c.Name == "pk_organizers");
        constraints.ShouldContain(c => c.Name == "ck_organizers_status");
        constraints.ShouldContain(c => c.Name == "pk_audit_records");
        constraints.ShouldContain(c => c.Name == "fk_audit_records_organizers_tenant_id" && c.Definition.Contains("ON DELETE RESTRICT", StringComparison.Ordinal));
        constraints.ShouldContain(c => c.Name == "fk_events_organizers_tenant_id" && c.Definition.Contains("ON DELETE RESTRICT", StringComparison.Ordinal));

        var indexes = await QueryAsync(connection,
            "SELECT indexname, indexdef FROM pg_indexes WHERE tablename = 'audit_records'",
            r => (Name: r.GetString(0), Definition: r.GetString(1)));
        indexes.ShouldContain(i => i.Name == "ix_audit_records_tenant_id_occurred_at_id" && i.Definition.Contains("(tenant_id, occurred_at DESC, id DESC)", StringComparison.Ordinal));
        indexes.ShouldContain(i => i.Name == "ix_audit_records_tenant_id_item_type_item_id_occurred_at" && i.Definition.Contains("(tenant_id, item_type, item_id, occurred_at DESC)", StringComparison.Ordinal));
        indexes.ShouldContain(i => i.Name == "ix_audit_records_tenant_id_actor_id_occurred_at" && i.Definition.Contains("(tenant_id, actor_id, occurred_at DESC)", StringComparison.Ordinal));

        var triggers = await QueryAsync(connection,
            "SELECT tgname FROM pg_trigger WHERE tgrelid = 'audit_records'::regclass AND NOT tgisinternal",
            r => r.GetString(0));
        triggers.ShouldBe(["trg_audit_records_no_truncate", "trg_audit_records_no_update_delete"], ignoreOrder: true);

        (await TestData.ReadOrganizerAsync(connectionString, ApiFactory.DefaultTenantId)).ShouldBe(("Default organizer", "Active"));
    }

    [Fact]
    public async Task Migrations_apply_to_an_empty_database_and_create_the_events_schema()
    {
        var connectionString = await CreateEmptyDatabaseAsync();

        await PostgresFixture.MigrateAsync(connectionString);

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();

        var columns = await QueryAsync(connection,
            "SELECT column_name, data_type, is_nullable, coalesce(character_maximum_length, 0) FROM information_schema.columns WHERE table_name = 'events'",
            r => (Name: r.GetString(0), Type: r.GetString(1), Nullable: r.GetString(2) == "YES", Length: r.GetInt32(3)));
        var byName = columns.ToDictionary(c => c.Name);
        byName["id"].ShouldBe(("id", "uuid", false, 0));
        byName["tenant_id"].ShouldBe(("tenant_id", "uuid", false, 0));
        byName["title"].ShouldBe(("title", "character varying", false, 200));
        byName["description"].ShouldBe(("description", "character varying", true, 4000));
        byName["starts_at"].ShouldBe(("starts_at", "timestamp with time zone", false, 0));
        byName["ends_at"].ShouldBe(("ends_at", "timestamp with time zone", false, 0));
        byName["version"].ShouldBe(("version", "bigint", false, 0));
        byName["created_at"].ShouldBe(("created_at", "timestamp with time zone", false, 0));
        byName["created_by"].ShouldBe(("created_by", "character varying", false, 100));
        byName["updated_at"].ShouldBe(("updated_at", "timestamp with time zone", false, 0));
        byName["updated_by"].ShouldBe(("updated_by", "character varying", false, 100));
        byName["is_deleted"].ShouldBe(("is_deleted", "boolean", false, 0));
        byName["deleted_at"].ShouldBe(("deleted_at", "timestamp with time zone", true, 0));
        byName["deleted_by"].ShouldBe(("deleted_by", "character varying", true, 100));
        columns.Count.ShouldBe(14);

        var constraints = await QueryAsync(connection,
            "SELECT conname, pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = 'events'::regclass",
            r => (Name: r.GetString(0), Definition: r.GetString(1)));
        constraints.ShouldContain(c => c.Name == "pk_events" && c.Definition.StartsWith("PRIMARY KEY (id)", StringComparison.Ordinal));
        constraints.ShouldContain(c => c.Name == "ck_events_ends_after_starts" && c.Definition.Contains("ends_at > starts_at", StringComparison.Ordinal));
        constraints.ShouldNotContain(c => c.Definition.StartsWith("UNIQUE", StringComparison.Ordinal));

        var indexes = await QueryAsync(connection,
            "SELECT indexname, indexdef FROM pg_indexes WHERE tablename = 'events'",
            r => (Name: r.GetString(0), Definition: r.GetString(1)));
        indexes.ShouldContain(i => i.Name == "ix_events_tenant_id_starts_at_id" && i.Definition.Contains("(tenant_id, starts_at, id)", StringComparison.Ordinal));
        indexes.ShouldContain(i => i.Name == "ix_events_tenant_id_created_at_id" && i.Definition.Contains("(tenant_id, created_at, id)", StringComparison.Ordinal));
        indexes.ShouldNotContain(i => i.Definition.Contains("UNIQUE", StringComparison.Ordinal) && i.Name != "pk_events");
    }

    [Fact]
    public async Task A_check_constraint_violation_surfaces_as_a_conflict()
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Use(ApiFactory.DefaultTenantId);
        var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var created = Event.Create("Valid", null, DateTimeOffset.UtcNow.AddDays(1), DateTimeOffset.UtcNow.AddDays(1).AddHours(1), DateTimeOffset.UtcNow);
        db.Add(created);

        // Bypass the domain rule to prove the database enforces it too.
        db.Entry(created).Property(e => e.EndsAt).CurrentValue = created.StartsAt.AddHours(-1);

        await Should.ThrowAsync<ConflictException>(() => unitOfWork.SaveChangesAsync(CancellationToken.None));
    }

    [Fact]
    public async Task The_model_has_no_pending_changes()
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();

        db.Database.HasPendingModelChanges().ShouldBeFalse();
        (await db.Database.GetPendingMigrationsAsync()).ShouldBeEmpty();
    }

    private async Task<string> CreateEmptyDatabaseAsync()
    {
        var name = $"migration_check_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(Factory.ConnectionString))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {name}", admin);
            await create.ExecuteNonQueryAsync();
        }

        return new NpgsqlConnectionStringBuilder(Factory.ConnectionString) { Database = name }.ConnectionString;
    }

    private static async Task<List<T>> QueryAsync<T>(NpgsqlConnection connection, string sql, Func<NpgsqlDataReader, T> map)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var results = new List<T>();
        while (await reader.ReadAsync())
        {
            results.Add(map(reader));
        }

        return results;
    }
}
