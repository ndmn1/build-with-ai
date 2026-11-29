namespace Acme.Ticketing.Domain.Common;

/// <summary>
/// An entity whose delete is recorded instead of removing the row. Deleted rows are hidden by the
/// <c>SoftDelete</c> named query filter (D05). Only persistence writes these members.
/// </summary>
public interface ISoftDeletable
{
    bool IsDeleted { get; }

    DateTimeOffset? DeletedAt { get; }

    string? DeletedBy { get; }
}
