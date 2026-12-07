using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Caching;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Events;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Acme.Ticketing.UnitTests.Application.Caching;

/// <summary>FR-1101, FR-1105, FR-1106: the event decorator reads through the cache and invalidates the scopes of the table, in a finally.</summary>
public sealed class CachedEventServiceTests : IDisposable
{
    private static readonly Guid Tenant = Guid.Parse("0193f1d2-0000-7000-8000-000000000001");
    private static readonly DateTimeOffset Moment = new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeReadCache _cache = new();
    private readonly IEventService _inner = Substitute.For<IEventService>();
    private readonly CacheTelemetry _telemetry = new();

    public void Dispose() => _telemetry.Dispose();

    private CachedEventService Service()
    {
        var tenant = Substitute.For<ITenantContext>();
        tenant.TenantId.Returns(Tenant);
        var reader = new CachedReader(_cache, new SingleFlight(), _telemetry, Options.Create(new CacheOptions { Enabled = true }));
        return new CachedEventService(_inner, tenant, reader, new CacheInvalidator(_cache, _telemetry));
    }

    private static EventResponse Event(Guid id) =>
        new(id, "Jazz", null, Moment, Moment.AddHours(3), new EventVenueResponse(Guid.NewGuid(), "Hall"), 1, Moment, "a", Moment, "a");

    [Fact]
    public async Task A_second_get_is_served_by_the_cache_with_the_same_content()
    {
        var id = Guid.NewGuid();
        _inner.GetAsync(id, Arg.Any<CancellationToken>()).Returns(Event(id));
        var service = Service();

        var first = await service.GetAsync(id, CancellationToken.None);
        var second = await service.GetAsync(id, CancellationToken.None);

        second.ShouldBe(first);
        await _inner.Received(1).GetAsync(id, Arg.Any<CancellationToken>());
        _cache.Stores.ShouldHaveSingleItem().Key.ShouldBe(CacheKeys.Event(Tenant, id).Key);
    }

    [Fact]
    public async Task A_list_with_a_different_sort_is_a_separate_answer()
    {
        _inner.ListAsync(Arg.Any<ListEventsQuery>(), Arg.Any<CancellationToken>())
            .Returns(new PagedResult<EventResponse>([Event(Guid.NewGuid())], 1, 20, 1));
        var service = Service();
        var query = new ListEventsQuery(1, 20, null, null, null, EventSortField.StartsAt, false);

        await service.ListAsync(query, CancellationToken.None);
        await service.ListAsync(query with { SortDescending = true }, CancellationToken.None);
        await service.ListAsync(query, CancellationToken.None);

        await _inner.Received(2).ListAsync(Arg.Any<ListEventsQuery>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Create_and_update_invalidate_events()
    {
        var created = Event(Guid.NewGuid());
        _inner.CreateAsync(default!, default).ReturnsForAnyArgs(created);
        _inner.UpdateAsync(default!, default).ReturnsForAnyArgs(created);
        var service = Service();

        await service.CreateAsync(new CreateEventCommand("Jazz", null, Moment, Moment.AddHours(1)), CancellationToken.None);
        await service.UpdateAsync(new UpdateEventCommand(created.Id, "Jazz", null, Moment, Moment.AddHours(1), 1), CancellationToken.None);

        _cache.Invalidations.Count.ShouldBe(2);
        _cache.Invalidations.ShouldAllBe(i => i.Select(s => s.Name).SequenceEqual(new[] { "events" }));
    }

    [Fact]
    public async Task Delete_invalidates_events_and_the_ticket_types_of_the_event_even_when_refused()
    {
        var id = Guid.NewGuid();
        _inner.DeleteAsync(id, Arg.Any<CancellationToken>()).Returns<Task>(_ => throw new ConflictException("sold"));

        await Should.ThrowAsync<ConflictException>(() => Service().DeleteAsync(id, CancellationToken.None));

        _cache.Invalidations.ShouldHaveSingleItem().Select(s => s.Name).ShouldBe(["events", $"ticket-types:{id}"]);
    }
}
