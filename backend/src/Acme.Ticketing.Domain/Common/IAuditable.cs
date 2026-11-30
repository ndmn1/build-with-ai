namespace Acme.Ticketing.Domain.Common;

/// <summary>
/// An entity whose create, update and delete each leave an audit record (SEC-07, FR-114; research R29).
/// Implement <see cref="AuditItemType"/> explicitly, so it is neither mapped nor part of any API response.
/// </summary>
public interface IAuditable
{
    /// <summary>The item type in audit records and actions, for example <c>event</c> (→ <c>event.created</c>).</summary>
    string AuditItemType { get; }
}
