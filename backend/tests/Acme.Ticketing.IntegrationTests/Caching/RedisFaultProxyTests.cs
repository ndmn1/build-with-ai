using Acme.Ticketing.Application.Caching;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Caching;

/// <summary>The fault proxy of research R110 forwards, cuts, delays and black-holes the cache link and puts it back, without stopping the container.</summary>
public sealed class RedisFaultProxyTests : IAsyncLifetime
{
    private static readonly Guid Tenant = Guid.Parse("0193f1d2-0000-7000-8000-000000000001");
    private static readonly Guid Id = Guid.Parse("0193f3b0-2a1b-7c3d-8e4f-5a6b7c8d9e01");

    private RedisFaultProxy _proxy = null!;
    private CacheHarness _harness = null!;

    public async ValueTask InitializeAsync()
    {
        await PostgresFixture.Current.FlushRedisAsync();
        _proxy = new RedisFaultProxy(PostgresFixture.Current.RedisConnectionString);
        _harness = await CacheHarness.StartAsync(_proxy.Endpoint, configure: o => o.Breaker.FailuresBeforeOpen = 100);
    }

    public async ValueTask DisposeAsync()
    {
        await _harness.DisposeAsync();
        await _proxy.DisposeAsync();
    }

    private async Task<CacheLookup> LookupAsync() => await _harness.Cache.LookupAsync(CacheKeys.Event(Tenant, Id), CancellationToken.None);

    private async Task WaitForAsync(CacheLookupStatus status)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            if ((await LookupAsync()).Status == status)
            {
                return;
            }

            await Task.Delay(200);
        }

        throw new TimeoutException($"The cache never reached {status}.");
    }

    [Fact]
    public async Task It_forwards_when_nothing_is_wrong() =>
        (await LookupAsync()).Status.ShouldBe(CacheLookupStatus.Miss);

    [Fact]
    public async Task A_cut_link_is_unavailable_and_comes_back_after_restore()
    {
        _proxy.Cut();
        (await LookupAsync()).Status.ShouldBe(CacheLookupStatus.Unavailable);

        _proxy.Restore();

        await WaitForAsync(CacheLookupStatus.Miss);
    }

    [Fact]
    public async Task A_black_hole_times_out_at_the_limit_and_comes_back_after_restore()
    {
        _proxy.BlackHole();
        await Task.Delay(300);
        var started = DateTime.UtcNow;

        var lookup = await LookupAsync();

        lookup.Status.ShouldBe(CacheLookupStatus.Unavailable);
        lookup.Reason.ShouldBeOneOf(FallbackReason.Timeout, FallbackReason.Error);
        (DateTime.UtcNow - started).ShouldBeLessThan(TimeSpan.FromSeconds(2));
        _proxy.Restore();
        await WaitForAsync(CacheLookupStatus.Miss);
    }

    [Fact]
    public async Task A_delay_beyond_the_limit_is_a_timeout()
    {
        await LookupAsync();
        _proxy.Delay(600);

        var lookup = await LookupAsync();

        lookup.Status.ShouldBe(CacheLookupStatus.Unavailable);
        lookup.Reason.ShouldBe(FallbackReason.Timeout);
        _proxy.Restore();
        await WaitForAsync(CacheLookupStatus.Miss);
    }
}
