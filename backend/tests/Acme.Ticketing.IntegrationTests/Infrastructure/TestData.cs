using System.Text.Json;
using Npgsql;

namespace Acme.Ticketing.IntegrationTests.Infrastructure;

/// <summary>Arranges and inspects rows directly in the database, bypassing the API and its filters.</summary>
public static class TestData
{
    /// <summary>Organizer A: the default organizer, active. Re-inserted by every database reset.</summary>
    public static readonly Guid OrganizerA = ApiFactory.DefaultTenantId;

    /// <summary>Organizer B: another active organizer. Re-inserted by every database reset.</summary>
    public static readonly Guid OrganizerB = Guid.Parse("0193f1d2-0000-7000-8000-0000000000ff");

    /// <summary>Organizer C: suspended. Inserted by the tests that need it.</summary>
    public static readonly Guid OrganizerC = Guid.Parse("0193f1d2-0000-7000-8000-0000000000fc");

    /// <summary>The organizer that is not the caller's in feature 001 tests: organizer B, so its events satisfy the FK.</summary>
    public static readonly Guid OtherTenantId = OrganizerB;

    public static async Task InsertOrganizerAsync(string connectionString, Guid id, string name, string status = "Active")
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO organizers (id, name, status, version, created_at, created_by, updated_at, updated_by)
            VALUES (@id, @name, @status, 1, now(), 'seed', now(), 'seed')
            ON CONFLICT (id) DO UPDATE SET name = excluded.name, status = excluded.status
            """,
            connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("status", status);
        await command.ExecuteNonQueryAsync();
    }

    public static Task InsertSuspendedOrganizerCAsync(string connectionString) =>
        InsertOrganizerAsync(connectionString, OrganizerC, "Organizer C", "Suspended");

    /// <summary>Name and status of one organizer, or null when it is not on the list.</summary>
    public static async Task<(string Name, string Status)?> ReadOrganizerAsync(string connectionString, Guid id)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT name, status FROM organizers WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync();
        return await reader.ReadAsync() ? (reader.GetString(0), reader.GetString(1)) : null;
    }

    public static async Task<long> CountOrganizersAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT count(*) FROM organizers", connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    public static async Task SetOrganizerStatusAsync(string connectionString, Guid id, string status)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("UPDATE organizers SET status = @status WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("status", status);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>The audit records of one item, oldest first, read with raw SQL past every filter (research R36).</summary>
    public static async Task<IReadOnlyList<AuditRow>> ReadAuditRecordsAsync(string connectionString, Guid itemId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT tenant_id, occurred_at, actor_id, actor_name, action, item_type, item_id, outcome, correlation_id, changes::text
            FROM audit_records WHERE item_id = @id ORDER BY occurred_at, id
            """,
            connection);
        command.Parameters.AddWithValue("id", itemId);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<AuditRow>();
        while (await reader.ReadAsync())
        {
            rows.Add(new AuditRow(
                reader.GetGuid(0),
                reader.GetFieldValue<DateTimeOffset>(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5),
                reader.GetGuid(6),
                reader.GetString(7),
                reader.GetString(8),
                JsonSerializer.Deserialize<List<AuditChangeRow>>(reader.GetString(9), JsonOptions) ?? []));
        }

        return rows;
    }

    /// <summary>Inserts one audit record directly (inserts are allowed; only updates and deletes are refused).</summary>
    public static async Task<Guid> InsertAuditRecordAsync(
        string connectionString,
        Guid tenantId,
        DateTimeOffset occurredAt,
        string actorId = "seed-actor",
        string action = "event.updated",
        string itemType = "event",
        Guid? itemId = null,
        Guid? id = null,
        string? actorName = null)
    {
        var recordId = id ?? Guid.CreateVersion7();
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO audit_records (id, tenant_id, occurred_at, actor_id, actor_name, action, item_type, item_id, outcome,
                                       correlation_id, changes, version, created_at, created_by, updated_at, updated_by)
            VALUES (@id, @tenant, @occurred, @actor, @actorName, @action, @itemType, @itemId, 'Succeeded',
                    'seed-correlation', '[]'::jsonb, 1, @occurred, 'seed', @occurred, 'seed')
            """,
            connection);
        command.Parameters.AddWithValue("id", recordId);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("occurred", occurredAt.ToUniversalTime());
        command.Parameters.AddWithValue("actor", actorId);
        command.Parameters.AddWithValue("actorName", (object?)actorName ?? DBNull.Value);
        command.Parameters.AddWithValue("action", action);
        command.Parameters.AddWithValue("itemType", itemType);
        command.Parameters.AddWithValue("itemId", itemId ?? Guid.CreateVersion7());
        await command.ExecuteNonQueryAsync();
        return recordId;
    }

    public static async Task<long> CountAuditRecordsAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT count(*) FROM audit_records", connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static async Task<Guid> InsertEventAsync(
        string connectionString,
        Guid? tenantId = null,
        string title = "Inserted event",
        DateTimeOffset? startsAt = null,
        DateTimeOffset? createdAt = null,
        bool isDeleted = false,
        Guid? id = null,
        Guid? venueId = null,
        DateTimeOffset? endsAt = null)
    {
        var eventId = id ?? Guid.CreateVersion7();
        var start = (startsAt ?? DateTimeOffset.UtcNow.AddDays(20)).ToUniversalTime();
        var end = (endsAt ?? start.AddHours(2)).ToUniversalTime();
        var created = (createdAt ?? DateTimeOffset.UtcNow).ToUniversalTime();

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        // venue_id only when a venue is given, so this also works on a database migrated to a pre-003 migration.
        const string WithoutVenue =
            """
            INSERT INTO events (id, tenant_id, title, description, starts_at, ends_at, version,
                                created_at, created_by, updated_at, updated_by, is_deleted, deleted_at, deleted_by)
            VALUES (@id, @tenant, @title, NULL, @starts, @ends, 1,
                    @created, 'seed', @created, 'seed', @deleted,
                    CASE WHEN @deleted THEN @created ELSE NULL END,
                    CASE WHEN @deleted THEN 'seed' ELSE NULL END)
            """;
        const string WithVenue =
            """
            INSERT INTO events (id, tenant_id, title, description, starts_at, ends_at, venue_id, version,
                                created_at, created_by, updated_at, updated_by, is_deleted, deleted_at, deleted_by)
            VALUES (@id, @tenant, @title, NULL, @starts, @ends, @venue, 1,
                    @created, 'seed', @created, 'seed', @deleted,
                    CASE WHEN @deleted THEN @created ELSE NULL END,
                    CASE WHEN @deleted THEN 'seed' ELSE NULL END)
            """;
        await using var command = new NpgsqlCommand(venueId is null ? WithoutVenue : WithVenue, connection);
        command.Parameters.AddWithValue("id", eventId);
        command.Parameters.AddWithValue("tenant", tenantId ?? ApiFactory.DefaultTenantId);
        command.Parameters.AddWithValue("title", title);
        command.Parameters.AddWithValue("starts", start);
        command.Parameters.AddWithValue("ends", end);
        if (venueId is { } venue)
        {
            command.Parameters.AddWithValue("venue", venue);
        }
        command.Parameters.AddWithValue("created", created);
        command.Parameters.AddWithValue("deleted", isDeleted);
        await command.ExecuteNonQueryAsync();
        return eventId;
    }

    public static async Task SoftDeleteAsync(string connectionString, Guid id)
    {
        await ExecuteAsync(connectionString, "UPDATE events SET is_deleted = true, deleted_at = now(), deleted_by = 'seed' WHERE id = @id", id);
    }

    public static async Task<EventRow?> ReadEventAsync(string connectionString, Guid id)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT tenant_id, title, version, is_deleted, deleted_at, deleted_by, updated_at FROM events WHERE id = @id",
            connection);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return null;
        }

        return new EventRow(
            reader.GetGuid(0),
            reader.GetString(1),
            reader.GetInt64(2),
            reader.GetBoolean(3),
            reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.GetFieldValue<DateTimeOffset>(6));
    }

    public static async Task<long> CountEventsAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT count(*) FROM events", connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>Inserts a venue directly (feature 003), so tests can arrange state without the venue endpoints.</summary>
    public static async Task<Guid> InsertVenueAsync(
        string connectionString,
        Guid? tenantId = null,
        string name = "Inserted venue",
        int capacity = 500,
        string city = "Berlin",
        string country = "DE",
        string timeZone = "Europe/Berlin",
        DateTimeOffset? createdAt = null,
        Guid? id = null)
    {
        var venueId = id ?? Guid.CreateVersion7();
        var created = (createdAt ?? DateTimeOffset.UtcNow).ToUniversalTime();

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO venues (id, tenant_id, name, address_line1, address_line2, city, region, postal_code, country,
                                time_zone, capacity, version, created_at, created_by, updated_at, updated_by)
            VALUES (@id, @tenant, @name, 'Main St 1', NULL, @city, NULL, NULL, @country,
                    @timeZone, @capacity, 1, @created, 'seed', @created, 'seed')
            """,
            connection);
        command.Parameters.AddWithValue("id", venueId);
        command.Parameters.AddWithValue("tenant", tenantId ?? ApiFactory.DefaultTenantId);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("city", city);
        command.Parameters.AddWithValue("country", country);
        command.Parameters.AddWithValue("timeZone", timeZone);
        command.Parameters.AddWithValue("capacity", capacity);
        command.Parameters.AddWithValue("created", created);
        await command.ExecuteNonQueryAsync();
        return venueId;
    }

    /// <summary>
    /// Inserts a ticket type directly (feature 003). The price is stored as given, so pass it with the currency's
    /// scale (for example <c>25.00m</c> for EUR), as the domain would.
    /// </summary>
    public static async Task<Guid> InsertTicketTypeAsync(
        string connectionString,
        Guid eventId,
        Guid? tenantId = null,
        string name = "General admission",
        decimal price = 25.00m,
        string currency = "EUR",
        int quantity = 100,
        DateTimeOffset? salesStartsAt = null,
        DateTimeOffset? salesEndsAt = null,
        DateTimeOffset? createdAt = null,
        Guid? id = null)
    {
        var ticketTypeId = id ?? Guid.CreateVersion7();
        var created = (createdAt ?? DateTimeOffset.UtcNow).ToUniversalTime();

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO ticket_types (id, tenant_id, event_id, name, description, price, currency, quantity,
                                      sales_starts_at, sales_ends_at, version, created_at, created_by, updated_at, updated_by)
            VALUES (@id, @tenant, @event, @name, NULL, @price, @currency, @quantity,
                    @salesStarts, @salesEnds, 1, @created, 'seed', @created, 'seed')
            """,
            connection);
        command.Parameters.AddWithValue("id", ticketTypeId);
        command.Parameters.AddWithValue("tenant", tenantId ?? ApiFactory.DefaultTenantId);
        command.Parameters.AddWithValue("event", eventId);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("price", price);
        command.Parameters.AddWithValue("currency", currency);
        command.Parameters.AddWithValue("quantity", quantity);
        command.Parameters.AddWithValue("salesStarts", (object?)salesStartsAt?.ToUniversalTime() ?? DBNull.Value);
        command.Parameters.AddWithValue("salesEnds", (object?)salesEndsAt?.ToUniversalTime() ?? DBNull.Value);
        command.Parameters.AddWithValue("created", created);
        await command.ExecuteNonQueryAsync();
        return ticketTypeId;
    }

    /// <summary>Sets (or with <see langword="null"/> clears) an event's venue directly, without a version change.</summary>
    public static async Task SetEventVenueAsync(string connectionString, Guid eventId, Guid? venueId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("UPDATE events SET venue_id = @venue WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", eventId);
        command.Parameters.AddWithValue("venue", (object?)venueId ?? DBNull.Value);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>The tickets an event offers: the sum of its ticket types' quantities, 0 when it has none.</summary>
    public static async Task<long> ReadTicketsOfferedAsync(string connectionString, Guid eventId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT COALESCE(sum(quantity), 0)::bigint FROM ticket_types WHERE event_id = @id",
            connection);
        command.Parameters.AddWithValue("id", eventId);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>An event's venue ID, read past every filter; <see langword="null"/> when it has none.</summary>
    public static async Task<Guid?> ReadEventVenueIdAsync(string connectionString, Guid eventId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT venue_id FROM events WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", eventId);
        var value = await command.ExecuteScalarAsync();
        return value is Guid id ? id : null;
    }

    /// <summary>A venue's capacity and version, or null when the row doesn't exist.</summary>
    public static async Task<(int Capacity, long Version, string Name)?> ReadVenueAsync(string connectionString, Guid id)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT capacity, version, name FROM venues WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync();
        return await reader.ReadAsync() ? (reader.GetInt32(0), reader.GetInt64(1), reader.GetString(2)) : null;
    }

    /// <summary>A ticket type's quantity, price text and version, or null when the row doesn't exist.</summary>
    public static async Task<(int Quantity, string Price, long Version)?> ReadTicketTypeAsync(string connectionString, Guid id)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT quantity, price::text, version FROM ticket_types WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync();
        return await reader.ReadAsync() ? (reader.GetInt32(0), reader.GetString(1), reader.GetInt64(2)) : null;
    }

    /// <summary>A ticket type's version and last-change stamp, or null when the row doesn't exist.</summary>
    public static async Task<(long Version, DateTimeOffset UpdatedAt, string UpdatedBy)?> ReadTicketTypeStampAsync(string connectionString, Guid id)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT version, updated_at, updated_by FROM ticket_types WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync();
        return await reader.ReadAsync()
            ? (reader.GetInt64(0), reader.GetFieldValue<DateTimeOffset>(1), reader.GetString(2))
            : null;
    }

    public static async Task<long> CountRowsAsync(string connectionString, string table)
    {
        if (table is not ("venues" or "ticket_types" or "events" or "audit_records" or "check_ins"))
        {
            throw new ArgumentOutOfRangeException(nameof(table), table, "Only known tables can be counted.");
        }

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"SELECT count(*) FROM {table}", connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task ExecuteAsync(string connectionString, string sql, Guid id)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", id);
        await command.ExecuteNonQueryAsync();
    }
}

public sealed record AuditRow(
    Guid TenantId,
    DateTimeOffset OccurredAt,
    string ActorId,
    string? ActorName,
    string Action,
    string ItemType,
    Guid ItemId,
    string Outcome,
    string CorrelationId,
    IReadOnlyList<AuditChangeRow> Changes);

public sealed record AuditChangeRow(string Field, string? OldValue, string? NewValue);

public sealed record EventRow(
    Guid TenantId,
    string Title,
    long Version,
    bool IsDeleted,
    DateTimeOffset? DeletedAt,
    string? DeletedBy,
    DateTimeOffset UpdatedAt);
