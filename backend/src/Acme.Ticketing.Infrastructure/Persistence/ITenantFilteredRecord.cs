namespace Acme.Ticketing.Infrastructure.Persistence;

/// <summary>
/// An Infrastructure row that carries a tenant but is not a domain entity: it gets the <c>Tenant</c> named query filter like an
/// <c>ITenantOwned</c> entity, but the tenant interceptor never stamps it, because the writer sets the tenant from the event or
/// message it handles (feature 012 data-model.md). Cross-tenant operators ignore only that one filter on purpose.
/// </summary>
public interface ITenantFilteredRecord
{
    Guid TenantId { get; }
}
