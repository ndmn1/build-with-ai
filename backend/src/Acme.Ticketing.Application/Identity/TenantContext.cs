using Acme.Ticketing.Application.Abstractions;

namespace Acme.Ticketing.Application.Identity;

/// <summary>
/// Scoped holder of the organizer (research R26). The API sets it once per request from the validated tenant
/// claim; non-request work (the development seeder, background workers) creates a scope per organizer and sets
/// it before touching data. Until then, reading <see cref="TenantId"/> fails closed.
/// </summary>
public sealed class TenantContext : ITenantContext
{
    private Guid? _tenantId;

    public Guid TenantId => _tenantId ?? throw new TenantNotResolvedException();

    public bool HasTenant => _tenantId.HasValue;

    /// <summary>Sets the organizer for this scope. A second call throws, so the organizer can't change mid-scope.</summary>
    public void Use(Guid tenantId)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("The organizer ID must be a non-empty GUID.", nameof(tenantId));
        }

        if (_tenantId.HasValue)
        {
            throw new InvalidOperationException("The organizer is already set for this scope.");
        }

        _tenantId = tenantId;
    }
}
