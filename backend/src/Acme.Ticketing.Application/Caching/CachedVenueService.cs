using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Venues;

namespace Acme.Ticketing.Application.Caching;

/// <summary>
/// <see cref="IVenueService"/> with the two reads kept in the cache (research R97). It runs after the controller's permission and
/// organizer checks, and the tenant is the validated one from <see cref="ITenantContext"/>. A write calls the inner service and then
/// replaces the scopes it can change, in a <c>finally</c>, so a refused, failed or cancelled write still invalidates.
/// </summary>
public sealed class CachedVenueService(IVenueService inner, ITenantContext tenant, CachedReader reader, CacheInvalidator invalidator) : IVenueService
{
    public async Task<VenueResponse> CreateAsync(CreateVenueCommand command, CancellationToken cancellationToken)
    {
        try
        {
            return await inner.CreateAsync(command, cancellationToken);
        }
        finally
        {
            await invalidator.InvalidateAsync(CacheWrite.VenueCreate, tenant.TenantId);
        }
    }

    public Task<VenueResponse> GetAsync(Guid id, CancellationToken cancellationToken) =>
        reader.ReadAsync(CacheKeys.Venue(tenant.TenantId, id), ct => inner.GetAsync(id, ct), cancellationToken);

    public Task<PagedResult<VenueResponse>> ListAsync(ListVenuesQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return reader.ReadAsync(CacheKeys.VenueList(tenant.TenantId, query), ct => inner.ListAsync(query, ct), cancellationToken);
    }

    public async Task<VenueResponse> UpdateAsync(UpdateVenueCommand command, CancellationToken cancellationToken)
    {
        try
        {
            return await inner.UpdateAsync(command, cancellationToken);
        }
        finally
        {
            await invalidator.InvalidateAsync(CacheWrite.VenueUpdate, tenant.TenantId);
        }
    }

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        try
        {
            await inner.DeleteAsync(id, cancellationToken);
        }
        finally
        {
            await invalidator.InvalidateAsync(CacheWrite.VenueDelete, tenant.TenantId);
        }
    }
}
