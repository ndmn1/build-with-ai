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

    private const string AddOrganizersAndAuditTrail = "20261130182955_AddOrganizersAndAuditTrail";

    private const string AddVenuesAndTicketTypes = "20261202130102_AddVenuesAndTicketTypes";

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
        byName["venue_id"].ShouldBe(("venue_id", "uuid", true, 0));
        columns.Count.ShouldBe(15);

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
    public async Task Upgrading_feature_002_data_keeps_every_event_unchanged_with_no_venue()
    {
        var connectionString = await CreateEmptyDatabaseAsync();
        await using (var db = PostgresFixture.CreateDbContext(connectionString, Guid.Empty))
        {
            await db.GetService<IMigrator>().MigrateAsync(AddOrganizersAndAuditTrail);
        }

        await TestData.InsertOrganizerAsync(connectionString, ApiFactory.DefaultTenantId, "Default organizer");
        await TestData.InsertEventAsync(connectionString, title: "Current event");
        await TestData.InsertEventAsync(connectionString, title: "Past event", startsAt: DateTimeOffset.UtcNow.AddDays(-10));
        await TestData.InsertEventAsync(connectionString, title: "Deleted event", isDeleted: true);
        await using (var before = new NpgsqlConnection(connectionString))
        {
            await before.OpenAsync();
            await using var describe = new NpgsqlCommand("UPDATE events SET description = 'Kept as is' WHERE title = 'Current event'", before);
            await describe.ExecuteNonQueryAsync();
        }

        var rowsBefore = await ReadEventRowsAsync(connectionString, "row_to_json(e)::jsonb");

        await PostgresFixture.MigrateAsync(connectionString);

        (await ReadEventRowsAsync(connectionString, "row_to_json(e)::jsonb - 'venue_id'")).ShouldBe(rowsBefore);
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        var venues = await QueryAsync(connection, "SELECT count(*) FILTER (WHERE venue_id IS NOT NULL), count(*) FROM events", r => (WithVenue: r.GetInt64(0), All: r.GetInt64(1)));
        venues.ShouldBe([(0L, 3L)]);
    }

    [Fact]
    public async Task Migrations_create_the_venue_and_ticket_type_tables_with_their_constraints_and_indexes()
    {
        var connectionString = await CreateEmptyDatabaseAsync();

        await PostgresFixture.MigrateAsync(connectionString);

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        var constraints = await QueryAsync(connection,
            """
            SELECT conname, pg_get_constraintdef(oid), confdeltype::text
            FROM pg_constraint WHERE conrelid IN ('venues'::regclass, 'ticket_types'::regclass, 'events'::regclass)
            """,
            r => (Name: r.GetString(0), Definition: r.GetString(1), OnDelete: r.GetString(2)));
        var byName = constraints.ToDictionary(c => c.Name);
        foreach (var name in new[]
        {
            "pk_venues", "fk_venues_organizers_tenant_id", "ck_venues_capacity_range",
            "pk_ticket_types", "fk_ticket_types_events_event_id", "fk_ticket_types_organizers_tenant_id",
            "ck_ticket_types_price_range", "ck_ticket_types_currency_format", "ck_ticket_types_quantity_range", "ck_ticket_types_sales_period",
            "fk_events_venues_venue_id",
        })
        {
            byName.ShouldContainKey(name);
        }

        byName["fk_events_venues_venue_id"].OnDelete.ShouldBe("n");
        byName["fk_events_venues_venue_id"].Definition.ShouldContain("REFERENCES venues(id) ON DELETE SET NULL");
        byName["fk_ticket_types_events_event_id"].OnDelete.ShouldBe("a");
        byName["fk_venues_organizers_tenant_id"].Definition.ShouldContain("ON DELETE RESTRICT");
        byName["fk_ticket_types_organizers_tenant_id"].Definition.ShouldContain("ON DELETE RESTRICT");
        byName["ck_venues_capacity_range"].Definition.ShouldContain("1000000");
        byName["ck_ticket_types_price_range"].Definition.ShouldContain("scale(price) <= 4");

        var indexes = await QueryAsync(connection,
            "SELECT indexname, indexdef FROM pg_indexes WHERE tablename IN ('venues', 'ticket_types', 'events')",
            r => (Name: r.GetString(0), Definition: r.GetString(1)));
        indexes.ShouldContain(i => i.Name == "ux_venues_tenant_id_normalized_name" && i.Definition.Contains("UNIQUE", StringComparison.Ordinal) && i.Definition.Contains("(tenant_id, normalized_name)", StringComparison.Ordinal));
        indexes.ShouldContain(i => i.Name == "ix_venues_tenant_id_city_id" && i.Definition.Contains("(tenant_id, city, id)", StringComparison.Ordinal));
        indexes.ShouldContain(i => i.Name == "ix_venues_tenant_id_created_at_id" && i.Definition.Contains("(tenant_id, created_at, id)", StringComparison.Ordinal));
        indexes.ShouldContain(i => i.Name == "ux_ticket_types_event_id_normalized_name" && i.Definition.Contains("UNIQUE", StringComparison.Ordinal) && i.Definition.Contains("(event_id, normalized_name)", StringComparison.Ordinal));
        indexes.ShouldContain(i => i.Name == "ix_ticket_types_event_id_price_id" && i.Definition.Contains("(event_id, price, id)", StringComparison.Ordinal));
        indexes.ShouldContain(i => i.Name == "ix_events_tenant_id_venue_id" && i.Definition.Contains("(tenant_id, venue_id)", StringComparison.Ordinal));

        // EF Core's indexes on the foreign keys whose columns no other index leads with.
        indexes.ShouldContain(i => i.Name == "ix_events_venue_id" && i.Definition.Contains("(venue_id)", StringComparison.Ordinal));
        indexes.ShouldContain(i => i.Name == "ix_ticket_types_tenant_id" && i.Definition.Contains("(tenant_id)", StringComparison.Ordinal));

        var columns = await QueryAsync(connection,
            """
            SELECT table_name || '.' || column_name, data_type, is_nullable, coalesce(character_maximum_length, 0), is_generated
            FROM information_schema.columns WHERE table_name IN ('venues', 'ticket_types')
            """,
            r => (Name: r.GetString(0), Type: r.GetString(1), Nullable: r.GetString(2) == "YES", Length: r.GetInt32(3), Generated: r.GetString(4)));
        var column = columns.ToDictionary(c => c.Name);
        column["venues.country"].ShouldBe(("venues.country", "character", false, 2, "NEVER"));
        column["venues.time_zone"].ShouldBe(("venues.time_zone", "character varying", false, 64, "NEVER"));
        column["venues.normalized_name"].ShouldBe(("venues.normalized_name", "character varying", false, 200, "ALWAYS"));
        column["ticket_types.price"].ShouldBe(("ticket_types.price", "numeric", false, 0, "NEVER"));
        column["ticket_types.currency"].ShouldBe(("ticket_types.currency", "character", false, 3, "NEVER"));
        column["ticket_types.normalized_name"].ShouldBe(("ticket_types.normalized_name", "character varying", false, 100, "ALWAYS"));
        column["ticket_types.sales_starts_at"].Nullable.ShouldBeTrue();
    }

    [Fact]
    public async Task Hard_deleting_an_event_that_has_ticket_types_is_refused_by_the_database()
    {
        var eventId = await TestData.InsertEventAsync(Factory.ConnectionString);
        await TestData.InsertTicketTypeAsync(Factory.ConnectionString, eventId);

        await using var connection = new NpgsqlConnection(Factory.ConnectionString);
        await connection.OpenAsync();
        await using var delete = new NpgsqlCommand("DELETE FROM events WHERE id = @id", connection);
        delete.Parameters.AddWithValue("id", eventId);
        var failure = await Should.ThrowAsync<PostgresException>(() => delete.ExecuteNonQueryAsync());

        failure.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        failure.ConstraintName.ShouldBe("fk_ticket_types_events_event_id");
    }

    [Fact]
    public async Task The_database_refuses_a_price_with_too_many_decimals_and_a_lower_case_currency()
    {
        var eventId = await TestData.InsertEventAsync(Factory.ConnectionString);

        var scale = await Should.ThrowAsync<PostgresException>(() => TestData.InsertTicketTypeAsync(Factory.ConnectionString, eventId, name: "Scale", price: 1.00001m));
        var currency = await Should.ThrowAsync<PostgresException>(() => TestData.InsertTicketTypeAsync(Factory.ConnectionString, eventId, name: "Currency", currency: "eur"));

        scale.ConstraintName.ShouldBe("ck_ticket_types_price_range");
        currency.ConstraintName.ShouldBe("ck_ticket_types_currency_format");
    }

    [Fact]
    public async Task A_check_constraint_violation_surfaces_as_a_conflict()
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Use(ApiFactory.DefaultTenantId);
        var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var created = Event.Create("Valid", null, DateTimeOffset.UtcNow.AddDays(1), DateTimeOffset.UtcNow.AddDays(1).AddHours(1), null, DateTimeOffset.UtcNow);
        db.Add(created);

        // Bypass the domain rule to prove the database enforces it too.
        db.Entry(created).Property(e => e.EndsAt).CurrentValue = created.StartsAt.AddHours(-1);

        await Should.ThrowAsync<ConflictException>(() => unitOfWork.SaveChangesAsync(CancellationToken.None));
    }

    /// <summary>Feature 004 (T003, research R67): the migration is additive; existing rows keep every column value.</summary>
    [Fact]
    public async Task Upgrading_feature_003_data_keeps_every_event_and_ticket_type_unchanged()
    {
        var connectionString = await CreateEmptyDatabaseAsync();
        await using (var db = PostgresFixture.CreateDbContext(connectionString, Guid.Empty))
        {
            await db.GetService<IMigrator>().MigrateAsync(AddVenuesAndTicketTypes);
        }

        await TestData.InsertOrganizerAsync(connectionString, ApiFactory.DefaultTenantId, "Default organizer");
        var venueId = await TestData.InsertVenueAsync(connectionString, name: "Hall", capacity: 500);
        var eventId = await TestData.InsertEventAsync(connectionString, title: "With types", venueId: venueId);
        await TestData.InsertTicketTypeAsync(connectionString, eventId, name: "General", quantity: 100);
        await TestData.InsertTicketTypeAsync(connectionString, eventId, name: "VIP", price: 99.50m, quantity: 10);
        await TestData.InsertEventAsync(connectionString, title: "Deleted", isDeleted: true);
        var before = await ReadRowsAsync(connectionString);

        await PostgresFixture.MigrateAsync(connectionString);

        (await ReadRowsAsync(connectionString)).ShouldBe(before);
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        var tables = await QueryAsync(connection,
            "SELECT table_name FROM information_schema.tables WHERE table_name IN ('orders', 'order_lines', 'payments', 'tickets', 'idempotency_records')",
            r => r.GetString(0));
        tables.ShouldBe(["orders", "order_lines", "payments", "tickets", "idempotency_records"], ignoreOrder: true);
    }

    [Fact]
    public async Task Migrations_create_the_order_tables_with_their_check_constraints_keys_and_indexes()
    {
        await using var connection = new NpgsqlConnection(Factory.ConnectionString);
        await connection.OpenAsync();
        var constraints = await QueryAsync(connection,
            """
            SELECT conname, pg_get_constraintdef(oid), confdeltype::text
            FROM pg_constraint
            WHERE conrelid IN ('orders'::regclass, 'order_lines'::regclass, 'payments'::regclass, 'tickets'::regclass, 'idempotency_records'::regclass)
            """,
            r => (Name: r.GetString(0), Definition: r.GetString(1), OnDelete: r.GetString(2)));
        var byName = constraints.ToDictionary(c => c.Name);
        foreach (var name in new[]
        {
            "ck_orders_status_values", "ck_orders_total_range", "ck_orders_ticket_count_range", "ck_orders_declined_payment_count_range",
            "ck_orders_hold", "ck_order_lines_quantity_range", "ck_order_lines_unit_price_range", "ck_order_lines_line_total",
            "ck_payments_kind_values", "ck_payments_outcome_values", "ck_payments_amount_range", "ck_tickets_status_values",
            "ck_idempotency_records_state_values", "pk_orders", "pk_order_lines", "pk_payments", "pk_tickets", "pk_idempotency_records",
            "fk_orders_events_event_id", "fk_orders_organizers_tenant_id", "fk_order_lines_orders_order_id", "fk_payments_orders_order_id",
            "fk_tickets_orders_order_id", "fk_tickets_events_event_id", "fk_tickets_order_lines_order_line_id",
        })
        {
            byName.ShouldContainKey(name);
        }

        byName["fk_orders_events_event_id"].Definition.ShouldContain("ON DELETE RESTRICT");
        byName["fk_order_lines_ticket_types_ticket_type_id"].Definition.ShouldContain("ON DELETE SET NULL");
        byName["ck_orders_status_values"].Definition.ShouldContain("awaiting_payment");

        var indexes = (await QueryAsync(connection,
            "SELECT indexname, indexdef FROM pg_indexes WHERE tablename IN ('orders', 'order_lines', 'payments', 'tickets', 'idempotency_records')",
            r => (Name: r.GetString(0), Definition: r.GetString(1)))).ToDictionary(i => i.Name, i => i.Definition);
        indexes["ix_orders_tenant_id_attendee_id_request_key"].ShouldNotContain("UNIQUE");
        indexes["ix_orders_tenant_id_attendee_id_request_key"].ShouldContain("(tenant_id, attendee_id, request_key)");
        indexes["ix_orders_event_id_active"].ShouldContain("(event_id) WHERE");
        indexes["ix_orders_event_id_active"].ShouldContain("'awaiting_payment'");
        indexes["ix_orders_tenant_id_placed_at_id"].ShouldContain("(tenant_id, placed_at DESC, id DESC)");
        indexes["ix_orders_tenant_id_attendee_id_placed_at_id"].ShouldContain("(tenant_id, attendee_id, placed_at DESC, id DESC)");
        indexes["ix_orders_tenant_id_event_id"].ShouldContain("(tenant_id, event_id)");
        indexes["ix_orders_tenant_id_buyer_email_normalized"].ShouldContain("(tenant_id, buyer_email_normalized)");
        indexes["ux_order_lines_order_id_ticket_type_id"].ShouldContain("UNIQUE");
        indexes["ix_order_lines_ticket_type_id"].ShouldContain("(ticket_type_id)");
        indexes["ux_payments_order_id_kind_request_key"].ShouldContain("UNIQUE");
        indexes["ux_payments_order_id_kind_request_key"].ShouldContain("WHERE ((request_key IS NOT NULL) AND ((outcome)::text <> 'declined'::text))");
        indexes["ix_payments_order_id"].ShouldContain("(order_id)");
        indexes["ux_tickets_code"].ShouldContain("UNIQUE");
        indexes["ux_tickets_code"].ShouldContain("(code)");
        indexes["ix_tickets_tenant_id_event_id"].ShouldContain("(tenant_id, event_id)");
        indexes["ux_idempotency_records_tenant_id_caller_id_key"].ShouldContain("UNIQUE");
        indexes["ix_idempotency_records_expires_at"].ShouldContain("(expires_at)");
    }

    [Fact]
    public async Task The_database_refuses_a_hold_that_does_not_match_the_total_and_a_wrong_line_total()
    {
        var eventId = await TestData.InsertEventAsync(Factory.ConnectionString);
        var ticketTypeId = await TestData.InsertTicketTypeAsync(Factory.ConnectionString, eventId);
        var orderId = await OrderTestHelpers.InsertOrderAsync(
            Factory.ConnectionString, ApiFactory.DefaultTenantId, eventId, "attendee-1", "awaiting_payment", [new OrderTestHelpers.LineSpec(ticketTypeId, 1)]);

        var hold = await Should.ThrowAsync<PostgresException>(() =>
            OrderTestHelpers.ExecuteAsync(Factory.ConnectionString, "UPDATE orders SET hold_expires_at = NULL WHERE id = @id", orderId));
        var lineTotal = await Should.ThrowAsync<PostgresException>(() =>
            OrderTestHelpers.ExecuteAsync(Factory.ConnectionString, "UPDATE order_lines SET line_total = 1 WHERE order_id = @id", orderId));

        hold.ConstraintName.ShouldBe("ck_orders_hold");
        lineTotal.ConstraintName.ShouldBe("ck_order_lines_line_total");
    }

    [Fact]
    public async Task Hard_deleting_a_ticket_type_keeps_its_order_lines_without_the_reference()
    {
        var eventId = await TestData.InsertEventAsync(Factory.ConnectionString);
        var ticketTypeId = await TestData.InsertTicketTypeAsync(Factory.ConnectionString, eventId);
        var orderId = await OrderTestHelpers.InsertOrderAsync(
            Factory.ConnectionString, ApiFactory.DefaultTenantId, eventId, "attendee-1", "cancelled", [new OrderTestHelpers.LineSpec(ticketTypeId, 2, Name: "Kept name")]);

        await OrderTestHelpers.ExecuteAsync(Factory.ConnectionString, "DELETE FROM ticket_types WHERE id = @id", ticketTypeId);

        (await OrderTestHelpers.ScalarAsync<Guid?>(Factory.ConnectionString, "SELECT ticket_type_id FROM order_lines WHERE order_id = @id", orderId)).ShouldBeNull();
        (await OrderTestHelpers.ScalarAsync<string>(Factory.ConnectionString, "SELECT ticket_type_name FROM order_lines WHERE order_id = @id", orderId)).ShouldBe("Kept name");
    }

    [Fact]
    public async Task A_ticket_code_is_unique_across_organizers()
    {
        var eventA = await TestData.InsertEventAsync(Factory.ConnectionString);
        var eventB = await TestData.InsertEventAsync(Factory.ConnectionString, tenantId: TestData.OrganizerB);
        var typeA = await TestData.InsertTicketTypeAsync(Factory.ConnectionString, eventA);
        var typeB = await TestData.InsertTicketTypeAsync(Factory.ConnectionString, eventB, tenantId: TestData.OrganizerB);
        var orderA = await OrderTestHelpers.InsertOrderAsync(
            Factory.ConnectionString, TestData.OrganizerA, eventA, "attendee-1", "paid", [new OrderTestHelpers.LineSpec(typeA, 1)], tickets: true);
        var orderB = await OrderTestHelpers.InsertOrderAsync(
            Factory.ConnectionString, TestData.OrganizerB, eventB, "attendee-1", "paid", [new OrderTestHelpers.LineSpec(typeB, 1)], tickets: true);
        var codeA = await OrderTestHelpers.ScalarAsync<string>(Factory.ConnectionString, "SELECT code FROM tickets WHERE order_id = @id", orderA);

        var failure = await Should.ThrowAsync<PostgresException>(() => OrderTestHelpers.ExecuteAsync(
            Factory.ConnectionString, $"UPDATE tickets SET code = '{codeA}' WHERE order_id = @id", orderB));

        failure.SqlState.ShouldBe(PostgresErrorCodes.UniqueViolation);
        failure.ConstraintName.ShouldBe("ux_tickets_code");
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

    /// <summary>Every event, ticket type and venue row as JSON text in a fixed order.</summary>
    private static async Task<List<string>> ReadRowsAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        var rows = new List<string>();
        foreach (var table in new[] { "events", "ticket_types", "venues", "organizers" })
        {
            rows.AddRange(await QueryAsync(connection, $"SELECT row_to_json(t)::jsonb::text FROM {table} t ORDER BY id", r => r.GetString(0)));
        }

        return rows;
    }

    /// <summary>Every event row as JSON text in a fixed order; <paramref name="projection"/> may drop columns.</summary>
    private static async Task<List<string>> ReadEventRowsAsync(string connectionString, string projection)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        return await QueryAsync(connection, $"SELECT ({projection})::text FROM events e ORDER BY id", r => r.GetString(0));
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
