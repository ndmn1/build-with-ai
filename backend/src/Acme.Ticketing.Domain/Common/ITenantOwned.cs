namespace Acme.Ticketing.Domain.Common;

/// <summary>
/// An entity owned by one organizer (tenant). The tenant is stamped on insert by persistence and
/// never changes; every query is scoped by the <c>Tenant</c> named query filter (constitution II).
/// </summary>
public interface ITenantOwned
{
    Guid TenantId { get; }
}
