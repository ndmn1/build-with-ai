using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Caching;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Orders;
using Acme.Ticketing.Application.TicketTypes;
using Acme.Ticketing.Domain.Orders;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Acme.Ticketing.UnitTests.Application.Caching;

/// <summary>FR-1107, research R102: fields come from the cache, the three live figures from fresh counts on every read; writes invalidate the event's ticket types.</summary>
public sealed class CachedTicketTypeServiceTests : IDisposable
{
    private static readonly Guid Tenant = Guid.Parse("0193f1d2-0000-7000-8000-000000000001");
    private static readonly Guid EventId = Guid.Parse("0193f3b0-2a1b-7c3d-8e4f-5a6b7c8d9e01");
    private static readonly DateTimeOffset Moment = new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeReadCache _cache = new();
    private readonly ITicketTypeService _inner = Substitute.For<ITicketTypeService>();
    private readonly IOrderRepository _orders = Substitute.For<IOrderRepository>();
    private readonly CacheTelemetry _telemetry = new();

    public void Dispose() => _telemetry.Dispose();

    private CachedTicketTypeService Service()
    {
        var tenant = Substitute.For<ITenantContext>();
        tenant.TenantId.Returns(Tenant);
        var reader = new CachedReader(_cache, new SingleFlight(), _telemetry, Options.Create(new CacheOptions { Enabled = true }));
        return new CachedTicketTypeService(_inner, tenant, reader, new CacheInvalidator(_cache, _telemetry), _orders, TimeProvider.System);
    }

    private static TicketTypeResponse Type(Guid id, int sold = 0, int held = 0) =>
        new(id, EventId, "General", "d", 10.50m, "EUR", 100, null, null, 1, Moment, "a", Moment, "a")
        {
            TicketsSold = sold,
            TicketsHeld = held,
            TicketsAvailable = 100 - sold - held,
        };

    private void CountsReturn(Guid id, int sold, int held) =>
        _orders.GetTicketCountsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns(new TicketCounts(new Dictionary<Guid, (int Sold, int Held)> { [id] = (sold, held) }));

    [Fact]
    public async Task A_hit_adds_fresh_counts_and_changes_nothing_else()
    {
        var id = Guid.NewGuid();
        _inner.GetAsync(EventId, id, Arg.Any<CancellationToken>()).Returns(Type(id, sold: 5, held: 2));
        var service = Service();
        var miss = await service.GetAsync(EventId, id, CancellationToken.None);

        CountsReturn(id, sold: 30, held: 10);
        var hit = await service.GetAsync(EventId, id, CancellationToken.None);

        miss.TicketsSold.ShouldBe(5);
        hit.TicketsSold.ShouldBe(30);
        hit.TicketsHeld.ShouldBe(10);
        hit.TicketsAvailable.ShouldBe(60);
        (hit with { TicketsSold = 5, TicketsHeld = 2, TicketsAvailable = 93 }).ShouldBe(miss);
        await _inner.Received(1).GetAsync(EventId, id, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task What_is_stored_has_no_live_figures()
    {
        var id = Guid.NewGuid();
        _inner.GetAsync(EventId, id, Arg.Any<CancellationToken>()).Returns(Type(id, sold: 77, held: 11));

        await Service().GetAsync(EventId, id, CancellationToken.None);

        var stored = _cache.ValueOf(CacheKeys.TicketType(Tenant, EventId, id))!;
        stored.ShouldNotContain("ticketsSold", Case.Insensitive);
        stored.ShouldNotContain("ticketsHeld", Case.Insensitive);
        stored.ShouldNotContain("ticketsAvailable", Case.Insensitive);
        stored.ShouldContain("10.50");
    }

    [Fact]
    public async Task A_list_hit_rebuilds_the_page_with_one_counts_call_and_ticketsOffered()
    {
        var one = Guid.NewGuid();
        var two = Guid.NewGuid();
        var query = new ListTicketTypesQuery(EventId, 1, 20, TicketTypeSortField.Price, false);
        _inner.ListAsync(query, Arg.Any<CancellationToken>()).Returns(new PagedResult<TicketTypeResponse>(
            [Type(one), Type(two)], 1, 20, 2, new Dictionary<string, object> { [TicketTypeService.TicketsOfferedMetaKey] = 200L }));
        var service = Service();
        await service.ListAsync(query, CancellationToken.None);

        _orders.GetTicketCountsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns(new TicketCounts(new Dictionary<Guid, (int Sold, int Held)> { [one] = (4, 1), [two] = (0, 0) }));
        var page = await service.ListAsync(query, CancellationToken.None);

        page.Items.Select(i => i.TicketsSold).ShouldBe([4, 0]);
        page.TotalCount.ShouldBe(2);
        page.Extra![TicketTypeService.TicketsOfferedMetaKey].ShouldBe(200L);
        await _inner.Received(1).ListAsync(query, Arg.Any<CancellationToken>());
        await _orders.Received(1).GetTicketCountsAsync(Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 2), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task An_empty_list_hit_makes_no_counts_call()
    {
        var query = new ListTicketTypesQuery(EventId, 1, 20, TicketTypeSortField.Price, false);
        _inner.ListAsync(query, Arg.Any<CancellationToken>()).Returns(new PagedResult<TicketTypeResponse>(
            [], 1, 20, 0, new Dictionary<string, object> { [TicketTypeService.TicketsOfferedMetaKey] = 0L }));
        var service = Service();
        await service.ListAsync(query, CancellationToken.None);

        var page = await service.ListAsync(query, CancellationToken.None);

        page.Items.ShouldBeEmpty();
        await _orders.DidNotReceiveWithAnyArgs().GetTicketCountsAsync(default!, default, default);
    }

    [Fact]
    public async Task Writes_invalidate_the_ticket_types_of_the_event_and_rethrow_unchanged()
    {
        var created = Type(Guid.NewGuid());
        _inner.CreateAsync(default!, default).ReturnsForAnyArgs(created);
        _inner.UpdateAsync(default!, default).ReturnsForAnyArgs<Task<TicketTypeResponse>>(_ => throw new ConflictException("stale"));
        var service = Service();

        await service.CreateAsync(new CreateTicketTypeCommand(EventId, "n", null, 1m, "EUR", 1, null, null), CancellationToken.None);
        await Should.ThrowAsync<ConflictException>(() => service.UpdateAsync(new UpdateTicketTypeCommand(EventId, created.Id, "n", null, 1m, "EUR", 1, null, null, 1), CancellationToken.None));
        await service.DeleteAsync(EventId, created.Id, CancellationToken.None);

        _cache.Invalidations.Count.ShouldBe(3);
        _cache.Invalidations.ShouldAllBe(i => i.Select(s => s.Name).SequenceEqual(new[] { $"ticket-types:{EventId}" }));
    }
}
