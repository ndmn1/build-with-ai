using Acme.Ticketing.Application.Caching;
using Acme.Ticketing.Infrastructure.Caching;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Caching;

/// <summary>Contracts/cache-port.md rules 3 to 7 and research R100 against the real Redis container: tokens, compare-and-store, expiry and key layout.</summary>
public sealed class RedisReadCacheTests : IAsyncLifetime
{
    private static readonly Guid Tenant = Guid.Parse("0193f1d2-0000-7000-8000-000000000001");
    private static readonly Guid OtherTenant = Guid.Parse("0193f1d2-0000-7000-8000-000000000002");
    private static readonly Guid Id = Guid.Parse("0193f3b0-2a1b-7c3d-8e4f-5a6b7c8d9e01");
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(5);

    private CacheHarness _harness = null!;

    private RedisReadCache Cache => _harness.Cache;

    public async ValueTask InitializeAsync()
    {
        await PostgresFixture.Current.FlushRedisAsync();
        _harness = await CacheHarness.StartAsync(PostgresFixture.Current.RedisConnectionString);
    }

    public ValueTask DisposeAsync() => _harness.DisposeAsync();

    [Fact]
    public async Task A_lookup_on_a_missing_scope_is_a_miss_with_a_token_that_the_next_lookup_shares()
    {
        var first = await Cache.LookupAsync(CacheKeys.Event(Tenant, Id), CancellationToken.None);
        var second = await Cache.LookupAsync(CacheKeys.Event(Tenant, Id), CancellationToken.None);

        first.Status.ShouldBe(CacheLookupStatus.Miss);
        first.Token.ShouldNotBeNullOrEmpty();
        second.Token.ShouldBe(first.Token);
    }

    [Fact]
    public async Task A_store_with_the_current_token_is_kept_and_the_next_lookup_is_a_hit()
    {
        var key = CacheKeys.Event(Tenant, Id);
        var miss = await Cache.LookupAsync(key, CancellationToken.None);

        (await Cache.StoreAsync(key, miss.Token, "shape|{\"a\":1}", Ttl, CancellationToken.None)).ShouldBeTrue();
        var hit = await Cache.LookupAsync(key, CancellationToken.None);

        hit.Status.ShouldBe(CacheLookupStatus.Hit);
        hit.Payload.ShouldBe("shape|{\"a\":1}");
        hit.Token.ShouldBe(miss.Token);
    }

    [Fact]
    public async Task A_store_with_a_replaced_token_is_refused_and_keeps_nothing()
    {
        var key = CacheKeys.Event(Tenant, Id);
        var miss = await Cache.LookupAsync(key, CancellationToken.None);
        await Cache.InvalidateAsync([key.Scope], CancellationToken.None);

        (await Cache.StoreAsync(key, miss.Token, "shape|old", Ttl, CancellationToken.None)).ShouldBeFalse();

        (await Cache.LookupAsync(key, CancellationToken.None)).Status.ShouldBe(CacheLookupStatus.Miss);
    }

    [Fact]
    public async Task Invalidation_makes_older_answers_a_miss()
    {
        var key = CacheKeys.Event(Tenant, Id);
        var miss = await Cache.LookupAsync(key, CancellationToken.None);
        await Cache.StoreAsync(key, miss.Token, "shape|old", Ttl, CancellationToken.None);

        var result = await Cache.InvalidateAsync([key.Scope], CancellationToken.None);

        result.ShouldBe(InvalidationResult.Done);
        var after = await Cache.LookupAsync(key, CancellationToken.None);
        after.Status.ShouldBe(CacheLookupStatus.Miss);
        after.Token.ShouldNotBe(miss.Token);
    }

    [Fact]
    public async Task A_store_creates_a_missing_scope_with_the_readers_token()
    {
        var key = CacheKeys.Event(Tenant, Id);

        (await Cache.StoreAsync(key, "0.reader-token", "shape|x", Ttl, CancellationToken.None)).ShouldBeTrue();

        (await Cache.LookupAsync(key, CancellationToken.None)).Token.ShouldBe("0.reader-token");
    }

    [Fact]
    public async Task A_token_from_another_epoch_is_never_stored()
    {
        var key = CacheKeys.Event(Tenant, Id);

        (await Cache.StoreAsync(key, "9.some-other-epoch", "shape|x", Ttl, CancellationToken.None)).ShouldBeFalse();
    }

    [Fact]
    public async Task Entries_expire_after_the_ttl()
    {
        var key = CacheKeys.Event(Tenant, Id);
        var miss = await Cache.LookupAsync(key, CancellationToken.None);
        await Cache.StoreAsync(key, miss.Token, "shape|x", TimeSpan.FromMilliseconds(300), CancellationToken.None);

        await Task.Delay(600);

        (await Cache.LookupAsync(key, CancellationToken.None)).Status.ShouldBe(CacheLookupStatus.Miss);
    }

    [Fact]
    public async Task Two_tenants_never_share_an_entry()
    {
        var mine = CacheKeys.Event(Tenant, Id);
        var theirs = CacheKeys.Event(OtherTenant, Id);
        var token = (await Cache.LookupAsync(mine, CancellationToken.None)).Token;
        await Cache.StoreAsync(mine, token, "shape|mine", Ttl, CancellationToken.None);

        (await Cache.LookupAsync(theirs, CancellationToken.None)).Status.ShouldBe(CacheLookupStatus.Miss);
        await Cache.InvalidateAsync([theirs.Scope], CancellationToken.None);
        (await Cache.LookupAsync(mine, CancellationToken.None)).Status.ShouldBe(CacheLookupStatus.Hit);
    }

    [Fact]
    public async Task A_store_with_a_zero_ttl_is_refused()
    {
        var key = CacheKeys.Event(Tenant, Id);
        var miss = await Cache.LookupAsync(key, CancellationToken.None);

        (await Cache.StoreAsync(key, miss.Token, "shape|x", TimeSpan.Zero, CancellationToken.None)).ShouldBeFalse();
    }

    [Fact]
    public async Task Keys_start_with_the_tenant_in_braces_and_the_value_is_token_then_payload_with_an_expiry()
    {
        var key = CacheKeys.Event(Tenant, Id);
        var miss = await Cache.LookupAsync(key, CancellationToken.None);
        await Cache.StoreAsync(key, miss.Token, "shape|{\"a\":1}", Ttl, CancellationToken.None);

        var keys = (await PostgresFixture.Current.RedisCliAsync("KEYS", "*")).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        keys.ShouldNotBeEmpty();
        keys.ShouldAllBe(k => k.StartsWith($"{{{Tenant}}}:", StringComparison.Ordinal));
        (await PostgresFixture.Current.RedisCliAsync("GET", key.Key)).ShouldBe($"{miss.Token}|shape|{{\"a\":1}}");
        long.Parse(await PostgresFixture.Current.RedisCliAsync("PTTL", key.Key), System.Globalization.CultureInfo.InvariantCulture).ShouldBeGreaterThan(0);
        long.Parse(await PostgresFixture.Current.RedisCliAsync("TTL", key.Scope.Key(0)), System.Globalization.CultureInfo.InvariantCulture).ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task A_value_without_a_separator_is_returned_as_a_hit_for_the_reader_to_refuse()
    {
        var key = CacheKeys.Event(Tenant, Id);
        var miss = await Cache.LookupAsync(key, CancellationToken.None);
        await PostgresFixture.Current.RedisCliAsync("SET", key.Key, "damaged");

        var lookup = await Cache.LookupAsync(key, CancellationToken.None);

        lookup.Status.ShouldBe(CacheLookupStatus.Hit);
        lookup.Payload.ShouldBe("damaged");
        lookup.Token.ShouldBe(miss.Token);
    }
}
