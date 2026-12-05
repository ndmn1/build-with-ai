using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Orders;
using Acme.Ticketing.Application.TicketTypes;
using Acme.Ticketing.Domain.Orders;

namespace Acme.Ticketing.Application.Caching;

/// <summary>
/// <see cref="ITicketTypeService"/> with the two reads kept in the cache, without the live figures (research R102): the fields come
/// from the cache and sold, held and available are read from the database on every request, as the inner service does. A miss
/// returns the inner answer and keeps it with the three figures stripped.
/// </summary>
public sealed class CachedTicketTypeService(
    ITicketTypeService inner,
    ITenantContext tenant,
    CachedReader reader,
    CacheInvalidator invalidator,
    IOrderRepository orders,
    TimeProvider clock) : ITicketTypeService
{
    public async Task<TicketTypeResponse> CreateAsync(CreateTicketTypeCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        try
        {
            return await inner.CreateAsync(command, cancellationToken);
        }
        finally
        {
            await invalidator.InvalidateAsync(CacheWrite.TicketTypeCreate, tenant.TenantId, command.EventId);
        }
    }

    public Task<TicketTypeResponse> GetAsync(Guid eventId, Guid id, CancellationToken cancellationToken) =>
        reader.ReadAsync<CachedTicketType, TicketTypeResponse>(
            CacheKeys.TicketType(tenant.TenantId, eventId, id),
            ct => inner.GetAsync(eventId, id, ct),
            static response => response.ToCached(),
            async (cached, ct) => cached.ToResponse(await orders.GetTicketCountsAsync([cached.Id], clock.GetUtcNow(), ct)),
            cancellationToken);

    public Task<PagedResult<TicketTypeResponse>> ListAsync(ListTicketTypesQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return reader.ReadAsync<CachedTicketTypePage, PagedResult<TicketTypeResponse>>(
            CacheKeys.TicketTypeList(tenant.TenantId, query.EventId, query),
            ct => inner.ListAsync(query, ct),
            static page => new CachedTicketTypePage(
                [.. page.Items.Select(item => item.ToCached())],
                page.Page,
                page.PageSize,
                page.TotalCount,
                OfferedOf(page)),
            async (cached, ct) =>
            {
                var counts = cached.Items.Count == 0
                    ? TicketCounts.None
                    : await orders.GetTicketCountsAsync([.. cached.Items.Select(item => item.Id)], clock.GetUtcNow(), ct);
                return new PagedResult<TicketTypeResponse>(
                    [.. cached.Items.Select(item => item.ToResponse(counts))],
                    cached.Page,
                    cached.PageSize,
                    cached.TotalCount,
                    new Dictionary<string, object> { [TicketTypeService.TicketsOfferedMetaKey] = cached.TicketsOffered });
            },
            cancellationToken);
    }

    public async Task<TicketTypeResponse> UpdateAsync(UpdateTicketTypeCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        try
        {
            return await inner.UpdateAsync(command, cancellationToken);
        }
        finally
        {
            await invalidator.InvalidateAsync(CacheWrite.TicketTypeUpdate, tenant.TenantId, command.EventId);
        }
    }

    public async Task DeleteAsync(Guid eventId, Guid id, CancellationToken cancellationToken)
    {
        try
        {
            await inner.DeleteAsync(eventId, id, cancellationToken);
        }
        finally
        {
            await invalidator.InvalidateAsync(CacheWrite.TicketTypeDelete, tenant.TenantId, eventId);
        }
    }

    private static long OfferedOf(PagedResult<TicketTypeResponse> page) =>
        page.Extra is { } extra && extra.TryGetValue(TicketTypeService.TicketsOfferedMetaKey, out var offered)
            ? Convert.ToInt64(offered, System.Globalization.CultureInfo.InvariantCulture)
            : 0;
}
