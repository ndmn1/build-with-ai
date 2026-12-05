using Acme.Ticketing.Application.Caching;
using Acme.Ticketing.Infrastructure.Caching;
using Microsoft.Extensions.Time.Testing;

namespace Acme.Ticketing.IntegrationTests.Caching;

/// <summary>Contracts/cache-port.md rules 3 to 5 and 7: the same token and expiry rules as Redis, in one process, with a clock that can be moved.</summary>
public sealed class MemoryReadCacheTests
{
    private static readonly Guid Tenant = Guid.Parse("0193f1d2-0000-7000-8000-000000000001");
    private static readonly Guid OtherTenant = Guid.Parse("0193f1d2-0000-7000-8000-000000000002");
    private static readonly Guid Id = Guid.Parse("0193f3b0-2a1b-7c3d-8e4f-5a6b7c8d9e01");
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(5);

    private readonly FakeTimeProvider _clock = new();

    private MemoryReadCache Cache() => new(_clock);

    [Fact]
    public async Task A_lookup_on_a_missing_scope_is_a_miss_with_a_fresh_token()
    {
        var cache = Cache();

        var first = await cache.LookupAsync(CacheKeys.Venue(Tenant, Id), CancellationToken.None);

        first.Status.ShouldBe(CacheLookupStatus.Miss);
        first.Token.ShouldNotBeNullOrEmpty();
    }

    [Fact]
    public async Task A_store_with_the_current_token_is_kept_and_the_next_lookup_is_a_hit()
    {
        var cache = Cache();
        var key = CacheKeys.Venue(Tenant, Id);
        var miss = await cache.LookupAsync(key, CancellationToken.None);

        (await cache.StoreAsync(key, miss.Token, "shape|json", Ttl, CancellationToken.None)).ShouldBeTrue();

        var hit = await cache.LookupAsync(key, CancellationToken.None);
        hit.Status.ShouldBe(CacheLookupStatus.Hit);
        hit.Payload.ShouldBe("shape|json");
    }

    [Fact]
    public async Task A_store_with_a_replaced_token_returns_false_and_keeps_nothing()
    {
        var cache = Cache();
        var key = CacheKeys.Venue(Tenant, Id);
        var miss = await cache.LookupAsync(key, CancellationToken.None);
        await cache.InvalidateAsync([key.Scope], CancellationToken.None);

        (await cache.StoreAsync(key, miss.Token, "shape|old", Ttl, CancellationToken.None)).ShouldBeFalse();

        (await cache.LookupAsync(key, CancellationToken.None)).Status.ShouldBe(CacheLookupStatus.Miss);
    }

    [Fact]
    public async Task Invalidation_makes_older_answers_a_miss()
    {
        var cache = Cache();
        var key = CacheKeys.Venue(Tenant, Id);
        var miss = await cache.LookupAsync(key, CancellationToken.None);
        await cache.StoreAsync(key, miss.Token, "shape|old", Ttl, CancellationToken.None);

        (await cache.InvalidateAsync([key.Scope], CancellationToken.None)).ShouldBe(InvalidationResult.Done);

        (await cache.LookupAsync(key, CancellationToken.None)).Status.ShouldBe(CacheLookupStatus.Miss);
    }

    [Fact]
    public async Task Entries_expire_after_the_ttl()
    {
        var cache = Cache();
        var key = CacheKeys.Venue(Tenant, Id);
        var miss = await cache.LookupAsync(key, CancellationToken.None);
        await cache.StoreAsync(key, miss.Token, "shape|x", Ttl, CancellationToken.None);

        _clock.Advance(Ttl - TimeSpan.FromSeconds(1));
        (await cache.LookupAsync(key, CancellationToken.None)).Status.ShouldBe(CacheLookupStatus.Hit);
        _clock.Advance(TimeSpan.FromSeconds(2));

        (await cache.LookupAsync(key, CancellationToken.None)).Status.ShouldBe(CacheLookupStatus.Miss);
    }

    [Fact]
    public async Task Two_tenants_never_share_an_entry()
    {
        var cache = Cache();
        var mine = CacheKeys.Venue(Tenant, Id);
        var token = (await cache.LookupAsync(mine, CancellationToken.None)).Token;
        await cache.StoreAsync(mine, token, "shape|mine", Ttl, CancellationToken.None);

        (await cache.LookupAsync(CacheKeys.Venue(OtherTenant, Id), CancellationToken.None)).Status.ShouldBe(CacheLookupStatus.Miss);
    }

    [Fact]
    public async Task A_store_with_a_zero_ttl_is_refused()
    {
        var cache = Cache();
        var key = CacheKeys.Venue(Tenant, Id);
        var miss = await cache.LookupAsync(key, CancellationToken.None);

        (await cache.StoreAsync(key, miss.Token, "shape|x", TimeSpan.Zero, CancellationToken.None)).ShouldBeFalse();
    }
}
