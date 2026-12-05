using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Caching;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Venues;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Acme.Ticketing.UnitTests.Application.Caching;

/// <summary>FR-1101, FR-1102, FR-1105, FR-1106, FR-1109: the venue decorator reads through the cache, takes the tenant from the context, and invalidates in a finally.</summary>
public sealed class CachedVenueServiceTests : IDisposable
{
    private static readonly Guid Tenant = Guid.Parse("0193f1d2-0000-7000-8000-000000000001");
    private static readonly DateTimeOffset Moment = new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeReadCache _cache = new();
    private readonly IVenueService _inner = Substitute.For<IVenueService>();
    private readonly CacheTelemetry _telemetry = new();

    public void Dispose() => _telemetry.Dispose();

    private CachedVenueService Service()
    {
        var tenant = Substitute.For<ITenantContext>();
        tenant.TenantId.Returns(Tenant);
        tenant.HasTenant.Returns(true);
        var reader = new CachedReader(_cache, new SingleFlight(), _telemetry, Options.Create(new CacheOptions { Enabled = true }));
        return new CachedVenueService(_inner, tenant, reader, new CacheInvalidator(_cache, _telemetry));
    }

    private static VenueResponse Venue(Guid id, string name = "Riverside Hall") =>
        new(id, name, "Uferstraße 12", null, "Berlin", null, "10115", "DE", "Europe/Berlin", 800, 1, Moment, "a", Moment, "a");

    private static ListVenuesQuery Query(int page = 1, string? name = null) => new(page, 20, name, null, null, VenueSortField.Name, false);

    [Fact]
    public async Task A_second_get_is_served_by_the_cache_and_the_key_holds_the_tenant_of_the_context()
    {
        var id = Guid.NewGuid();
        _inner.GetAsync(id, Arg.Any<CancellationToken>()).Returns(Venue(id));
        var service = Service();

        var first = await service.GetAsync(id, CancellationToken.None);
        var second = await service.GetAsync(id, CancellationToken.None);

        second.ShouldBe(first);
        await _inner.Received(1).GetAsync(id, Arg.Any<CancellationToken>());
        _cache.Stores.ShouldHaveSingleItem().Key.ShouldBe(CacheKeys.Venue(Tenant, id).Key);
    }

    [Fact]
    public async Task A_list_with_another_filter_or_page_is_a_separate_answer()
    {
        _inner.ListAsync(Arg.Any<ListVenuesQuery>(), Arg.Any<CancellationToken>())
            .Returns(call => new PagedResult<VenueResponse>([Venue(Guid.NewGuid(), call.Arg<ListVenuesQuery>().Name ?? "all")], 1, 20, 1));
        var service = Service();

        await service.ListAsync(Query(), CancellationToken.None);
        await service.ListAsync(Query(), CancellationToken.None);
        await service.ListAsync(Query(page: 2), CancellationToken.None);
        await service.ListAsync(Query(name: "hall"), CancellationToken.None);

        await _inner.Received(3).ListAsync(Arg.Any<ListVenuesQuery>(), Arg.Any<CancellationToken>());
        _cache.Stores.Select(s => s.Key).Distinct().Count().ShouldBe(3);
    }

    [Fact]
    public async Task An_inner_exception_passes_through_and_nothing_is_stored()
    {
        var id = Guid.NewGuid();
        _inner.GetAsync(id, Arg.Any<CancellationToken>()).Returns<VenueResponse>(_ => throw NotFoundException.For("venue", id));

        await Should.ThrowAsync<NotFoundException>(() => Service().GetAsync(id, CancellationToken.None));

        _cache.Stores.ShouldBeEmpty();
    }

    [Fact]
    public async Task Create_invalidates_venues_after_the_inner_write()
    {
        var command = new CreateVenueCommand("Hall", "x", null, "Berlin", null, null, "DE", "Europe/Berlin", 10);
        _inner.CreateAsync(command, Arg.Any<CancellationToken>()).Returns(Venue(Guid.NewGuid()));

        await Service().CreateAsync(command, CancellationToken.None);

        _cache.Invalidations.ShouldHaveSingleItem().Select(s => s.Name).ShouldBe(["venues"]);
    }

    [Fact]
    public async Task Update_and_delete_invalidate_venues_and_events()
    {
        var update = new UpdateVenueCommand(Guid.NewGuid(), "Hall", "x", null, "Berlin", null, null, "DE", "Europe/Berlin", 10, 1);
        _inner.UpdateAsync(update, Arg.Any<CancellationToken>()).Returns(Venue(update.Id));
        var service = Service();

        await service.UpdateAsync(update, CancellationToken.None);
        await service.DeleteAsync(update.Id, CancellationToken.None);

        _cache.Invalidations.Count.ShouldBe(2);
        _cache.Invalidations.ShouldAllBe(i => i.Select(s => s.Name).SequenceEqual(new[] { "venues", "events" }));
        await _inner.Received(1).DeleteAsync(update.Id, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_refused_write_still_invalidates_and_rethrows_unchanged()
    {
        var failure = new ConflictException("duplicate");
        _inner.CreateAsync(default!, default).ReturnsForAnyArgs<Task<VenueResponse>>(_ => throw failure);

        var thrown = await Should.ThrowAsync<ConflictException>(() => Service().CreateAsync(new CreateVenueCommand("Hall", "x", null, "Berlin", null, null, "DE", "Europe/Berlin", 10), CancellationToken.None));

        thrown.ShouldBeSameAs(failure);
        _cache.Invalidations.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_cancelled_caller_still_invalidates()
    {
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();
        _inner.DeleteAsync(default, default).ReturnsForAnyArgs<Task>(_ => throw new OperationCanceledException(cancel.Token));

        await Should.ThrowAsync<OperationCanceledException>(() => Service().DeleteAsync(Guid.NewGuid(), cancel.Token));

        _cache.Invalidations.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_failing_invalidation_never_changes_the_writes_result()
    {
        _cache.FailInvalidation = true;
        var created = Venue(Guid.NewGuid());
        _inner.CreateAsync(default!, default).ReturnsForAnyArgs(created);

        var result = await Service().CreateAsync(new CreateVenueCommand("Hall", "x", null, "Berlin", null, null, "DE", "Europe/Berlin", 10), CancellationToken.None);

        result.ShouldBe(created);
    }
}
