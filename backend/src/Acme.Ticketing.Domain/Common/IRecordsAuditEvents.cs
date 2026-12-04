using Acme.Ticketing.Domain.Audit;

namespace Acme.Ticketing.Domain.Common;

/// <summary>
/// An entity whose own methods name the audited business actions, instead of the generic created / updated / deleted
/// records of <see cref="IAuditable"/> (feature 004 research R64). Each method adds a <see cref="PendingAuditEntry"/>;
/// persistence turns every pending entry into one audit record in the same save and then clears them. Implement the
/// members explicitly, so they are neither mapped nor part of any API response.
/// </summary>
public interface IRecordsAuditEvents
{
    /// <summary>The item type of the audit records, for example <c>order</c>.</summary>
    string AuditItemType { get; }

    /// <summary>The entries added since the last save, oldest first.</summary>
    IReadOnlyList<PendingAuditEntry> PendingAuditEntries { get; }

    /// <summary>Forgets the entries once persistence has turned them into audit records.</summary>
    void ClearPendingAuditEntries();
}

/// <summary>
/// One audited action waiting for the next save: the full action name (<c>order.placed</c>), the changed fields in the
/// API's names and text form, and whether the actor is the system (<c>order.expired</c>, <c>order.charge-reversed</c>)
/// rather than the signed-in user.
/// </summary>
public sealed record PendingAuditEntry(string Action, IReadOnlyList<AuditChange> Changes, bool BySystem);
