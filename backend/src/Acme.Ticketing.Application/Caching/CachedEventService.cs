using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Events;

namespace Acme.Ticketing.Application.Caching;

/// <summary>
/// <see cref="IEventService"/> with the two reads kept in the cache (research R97). Writes call the inner service and then
/// invalidate in a <c>finally</c>; the event's ticket types are cleared with it on delete (research R99).
/// </summary>
public sealed class CachedEventService(IEventService inner, ITenantContext tenant, CachedReader reader, CacheInvalidator invalidator) : IEventService
{
    public async Task<EventResponse> CreateAsync(CreateEventCommand command, CancellationToken cancellationToken)
    {
        try
        {
            return await inner.CreateAsync(command, cancellationToken);
        }
        finally
        {
            await invalidator.InvalidateAsync(CacheWrite.EventCreate, tenant.TenantId);
        }
    }

    public Task<EventResponse> GetAsync(Guid id, CancellationToken cancellationToken) =>
        reader.ReadAsync(CacheKeys.Event(tenant.TenantId, id), ct => inner.GetAsync(id, ct), cancellationToken);

    public Task<PagedResult<EventResponse>> ListAsync(ListEventsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return reader.ReadAsync(CacheKeys.EventList(tenant.TenantId, query), ct => inner.ListAsync(query, ct), cancellationToken);
    }

    public async Task<EventResponse> UpdateAsync(UpdateEventCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        try
        {
            return await inner.UpdateAsync(command, cancellationToken);
        }
        finally
        {
            await invalidator.InvalidateAsync(CacheWrite.EventUpdate, tenant.TenantId);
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
            await invalidator.InvalidateAsync(CacheWrite.EventDelete, tenant.TenantId, id);
        }
    }
}
