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
        Guid? id = null)
    {
        var eventId = id ?? Guid.CreateVersion7();
        var start = (startsAt ?? DateTimeOffset.UtcNow.AddDays(20)).ToUniversalTime();
        var created = (createdAt ?? DateTimeOffset.UtcNow).ToUniversalTime();

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO events (id, tenant_id, title, description, starts_at, ends_at, version,
                                created_at, created_by, updated_at, updated_by, is_deleted, deleted_at, deleted_by)
            VALUES (@id, @tenant, @title, NULL, @starts, @ends, 1,
                    @created, 'seed', @created, 'seed', @deleted,
                    CASE WHEN @deleted THEN @created ELSE NULL END,
                    CASE WHEN @deleted THEN 'seed' ELSE NULL END)
            """,
            connection);
        command.Parameters.AddWithValue("id", eventId);
        command.Parameters.AddWithValue("tenant", tenantId ?? ApiFactory.DefaultTenantId);
        command.Parameters.AddWithValue("title", title);
        command.Parameters.AddWithValue("starts", start);
        command.Parameters.AddWithValue("ends", start.AddHours(2));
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
