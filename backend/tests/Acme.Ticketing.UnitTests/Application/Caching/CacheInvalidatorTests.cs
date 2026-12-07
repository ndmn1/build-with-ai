using Acme.Ticketing.Application.Caching;
using Acme.Ticketing.Application.Events;
using Acme.Ticketing.Application.TicketTypes;
using Acme.Ticketing.Application.Venues;

namespace Acme.Ticketing.UnitTests.Application.Caching;

/// <summary>Research R99, contracts/cache-port.md: the invalidation table has one test per row, and invalidation never throws.</summary>
public sealed class CacheInvalidatorTests : IDisposable
{
    private static readonly Guid Tenant = Guid.Parse("0193f1d2-0000-7000-8000-000000000001");
    private static readonly Guid EventId = Guid.Parse("0193f3b0-2a1b-7c3d-8e4f-5a6b7c8d9e01");

    private readonly FakeReadCache _cache = new();
    private readonly CacheTelemetry _telemetry = new();
    private readonly MeterCapture _meter;

    public CacheInvalidatorTests() => _meter = new MeterCapture(_telemetry);

    public void Dispose()
    {
        _meter.Dispose();
        _telemetry.Dispose();
    }

    private static string[] Names(CacheWrite write) =>
        [.. CacheInvalidator.ScopesFor(write, Tenant, EventId).Select(s => s.Name)];

    [Fact]
    public void Venue_create_replaces_venues() => Names(CacheWrite.VenueCreate).ShouldBe(["venues"]);

    [Theory]
    [InlineData(CacheWrite.VenueUpdate)]
    [InlineData(CacheWrite.VenueDelete)]
    public void Venue_update_and_delete_replace_venues_and_events(CacheWrite write) => Names(write).ShouldBe(["venues", "events"]);

    [Theory]
    [InlineData(CacheWrite.EventCreate)]
    [InlineData(CacheWrite.EventUpdate)]
    public void Event_create_and_update_replace_events(CacheWrite write) => Names(write).ShouldBe(["events"]);

    [Fact]
    public void Event_delete_replaces_events_and_its_ticket_types() => Names(CacheWrite.EventDelete).ShouldBe(["events", $"ticket-types:{EventId}"]);

    [Theory]
    [InlineData(CacheWrite.TicketTypeCreate)]
    [InlineData(CacheWrite.TicketTypeUpdate)]
    [InlineData(CacheWrite.TicketTypeDelete)]
    public void Ticket_type_writes_replace_the_ticket_types_of_the_event(CacheWrite write) => Names(write).ShouldBe([$"ticket-types:{EventId}"]);

    [Fact]
    public void The_seeder_replaces_venues_events_and_each_seeded_events_ticket_types()
    {
        var other = Guid.Parse("0193f3b0-2a1b-7c3d-8e4f-5a6b7c8d9e02");

        var names = CacheInvalidator.ScopesForSeeder(Tenant, [EventId, other]).Select(s => s.Name);

        names.ShouldBe(["venues", "events", $"ticket-types:{EventId}", $"ticket-types:{other}"]);
    }

    [Fact]
    public void Every_scope_belongs_to_the_tenant()
    {
        foreach (var write in Enum.GetValues<CacheWrite>())
        {
            CacheInvalidator.ScopesFor(write, Tenant, EventId).ShouldAllBe(s => s.TenantId == Tenant);
        }
    }

    [Fact]
    public void A_write_that_needs_an_event_without_one_is_a_programming_error() =>
        Should.Throw<ArgumentException>(() => CacheInvalidator.ScopesFor(CacheWrite.TicketTypeUpdate, Tenant));

    [Fact]
    public async Task Invalidation_counts_one_per_affected_kind_with_the_outcome()
    {
        var result = await new CacheInvalidator(_cache, _telemetry).InvalidateAsync(CacheWrite.EventDelete, Tenant, EventId);

        result.ShouldBe(InvalidationResult.Done);
        _meter.Lines.ShouldBe(["cache.invalidations:kind=event,outcome=done:1", "cache.invalidations:kind=ticket-type,outcome=done:1"], ignoreOrder: true);
    }

    [Fact]
    public async Task A_failed_invalidation_is_counted_as_failed_and_never_throws()
    {
        _cache.FailInvalidation = true;

        var result = await new CacheInvalidator(_cache, _telemetry).InvalidateAsync(CacheWrite.VenueCreate, Tenant);

        result.ShouldBe(InvalidationResult.Failed);
        _meter.Lines.ShouldContain("cache.invalidations:kind=venue,outcome=failed:1");
    }

    [Fact]
    public async Task A_provider_that_throws_never_makes_invalidation_throw()
    {
        var result = await new CacheInvalidator(new ThrowingCache(), _telemetry).InvalidateAsync(CacheWrite.VenueCreate, Tenant);

        result.ShouldBe(InvalidationResult.Failed);
    }

    [Fact]
    public async Task A_provider_receives_a_token_that_the_caller_cannot_cancel()
    {
        var cache = new TokenRecordingCache();

        await new CacheInvalidator(cache, _telemetry).InvalidateAsync(CacheWrite.VenueCreate, Tenant);

        cache.Token.CanBeCanceled.ShouldBeTrue();
        cache.Token.IsCancellationRequested.ShouldBeFalse();
    }

    private sealed class ThrowingCache : IReadCache
    {
        public ValueTask<CacheLookup> LookupAsync(CacheEntryKey key, CancellationToken cancellationToken) => throw new InvalidOperationException("boom");

        public ValueTask<bool> StoreAsync(CacheEntryKey key, string token, string payload, TimeSpan ttl, CancellationToken cancellationToken) => throw new InvalidOperationException("boom");

        public ValueTask<InvalidationResult> InvalidateAsync(IReadOnlyCollection<CacheScope> scopes, CancellationToken cancellationToken) => throw new InvalidOperationException("boom");
    }

    private sealed class TokenRecordingCache : IReadCache
    {
        public CancellationToken Token { get; private set; }

        public ValueTask<CacheLookup> LookupAsync(CacheEntryKey key, CancellationToken cancellationToken) => ValueTask.FromResult(CacheLookup.Miss("t"));

        public ValueTask<bool> StoreAsync(CacheEntryKey key, string token, string payload, TimeSpan ttl, CancellationToken cancellationToken) => ValueTask.FromResult(false);

        public ValueTask<InvalidationResult> InvalidateAsync(IReadOnlyCollection<CacheScope> scopes, CancellationToken cancellationToken)
        {
            Token = cancellationToken;
            return ValueTask.FromResult(InvalidationResult.Done);
        }
    }

    // The invalidation table assumes which fields each answer holds (research R99). A new field is a possible new dependency
    // between scopes, so this list is reviewed on purpose: add the field here only after checking which writes must now invalidate it.
    [Fact]
    public void The_response_records_hold_only_the_reviewed_fields()
    {
        Properties<VenueResponse>().ShouldBe(
            ["AddressLine1", "AddressLine2", "Capacity", "City", "Country", "CreatedAt", "CreatedBy", "Id", "Name", "PostalCode", "Region", "TimeZone", "UpdatedAt", "UpdatedBy", "Version"]);
        Properties<EventResponse>().ShouldBe(
            ["CreatedAt", "CreatedBy", "Description", "EndsAt", "Id", "StartsAt", "Title", "UpdatedAt", "UpdatedBy", "Venue", "Version"]);
        Properties<EventVenueResponse>().ShouldBe(["Id", "Name"]);
        Properties<TicketTypeResponse>().ShouldBe(
            ["Quantity", "CreatedAt", "CreatedBy", "Currency", "Description", "EventId", "Id", "Name", "Price", "SalesEndsAt", "SalesStartsAt", "TicketsAvailable", "TicketsHeld", "TicketsSold", "UpdatedAt", "UpdatedBy", "Version"],
            ignoreOrder: true);
    }

    private static string[] Properties<T>() => [.. typeof(T).GetProperties().Select(p => p.Name).Order(StringComparer.Ordinal)];
}
