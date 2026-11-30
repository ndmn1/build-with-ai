namespace Acme.Ticketing.Domain.Common;

/// <summary>
/// Base type for every persisted entity: a UUID v7 identity, an optimistic-concurrency version and
/// audit fields. Only the persistence layer writes the version and audit fields (D04, D06, D07).
/// </summary>
public abstract class Entity
{
    protected Entity()
    {
        Id = Guid.CreateVersion7();
    }

    /// <summary>
    /// For an identity assigned outside the service, such as an organizer whose ID is the identity
    /// provider's <c>tenant_id</c> value (data-model.md "Organizer", the justified <c>D04</c> deviation).
    /// </summary>
    protected Entity(Guid id)
    {
        Id = id;
    }

    public Guid Id { get; private set; }

    public long Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public string CreatedBy { get; private set; } = string.Empty;

    public DateTimeOffset UpdatedAt { get; private set; }

    public string UpdatedBy { get; private set; } = string.Empty;

    /// <summary>
    /// Converts a timestamp to UTC and truncates it to whole microseconds, the precision PostgreSQL
    /// <c>timestamptz</c> stores, so a value read back equals the value returned at creation (research R5).
    /// </summary>
    public static DateTimeOffset UtcMicroseconds(DateTimeOffset value)
    {
        var ticks = value.UtcTicks;
        return new DateTimeOffset(ticks - (ticks % TimeSpan.TicksPerMicrosecond), TimeSpan.Zero);
    }
}
