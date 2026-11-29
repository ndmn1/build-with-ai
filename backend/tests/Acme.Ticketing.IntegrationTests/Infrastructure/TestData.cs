using Npgsql;

namespace Acme.Ticketing.IntegrationTests.Infrastructure;

/// <summary>Arranges and inspects rows directly in the database, bypassing the API and its filters.</summary>
public static class TestData
{
    public static readonly Guid OtherTenantId = Guid.Parse("0193f1d2-0000-7000-8000-0000000000ff");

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

public sealed record EventRow(
    Guid TenantId,
    string Title,
    long Version,
    bool IsDeleted,
    DateTimeOffset? DeletedAt,
    string? DeletedBy,
    DateTimeOffset UpdatedAt);
