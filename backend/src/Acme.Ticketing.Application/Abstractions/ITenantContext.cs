namespace Acme.Ticketing.Application.Abstractions;

/// <summary>
/// The organizer (tenant) the current operation acts for. In a request it comes only from the validated
/// credential's tenant claim; work outside a request sets it explicitly (research R26, SEC-06).
/// </summary>
public interface ITenantContext
{
    /// <summary>
    /// The organizer ID. Throws <see cref="Identity.TenantNotResolvedException"/> when no organizer is set, so a
    /// query can never run unscoped: it fails closed (research R26).
    /// </summary>
    Guid TenantId { get; }

    bool HasTenant { get; }
}
