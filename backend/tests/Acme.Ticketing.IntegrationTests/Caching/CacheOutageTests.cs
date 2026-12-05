using System.Net;
using System.Net.Http.Json;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Caching;

/// <summary>User Story 3 (FR-1109, FR-1110, FR-1111): a cache that cannot be used never changes an answer and never keeps a stale one.</summary>
public sealed class CacheOutageTests : CacheTestBase
{
    private static readonly Dictionary<string, string?> Fast = new()
    {
        ["Cache:OperationTimeoutMilliseconds"] = "300",
        ["Cache:EpochCheckSeconds"] = "1",
        ["Cache:Breaker:FailuresBeforeOpen"] = "3",
        ["Cache:Breaker:OpenSeconds"] = "1",
    };

    private readonly List<RedisFaultProxy> _proxies = [];

    public override async ValueTask DisposeAsync()
    {
        foreach (var proxy in _proxies)
        {
            await proxy.DisposeAsync();
        }

        await base.DisposeAsync();
    }

    [Fact]
    public async Task While_the_cache_is_cut_every_read_is_still_answered_correctly_and_the_service_stays_ready()
    {
        var proxy = NewProxy();
        var copy = await StartCopyAsync(SettingsFor(proxy));
        var (venueId, eventId, ticketTypeId) = await ArrangeAsync(copy.Admin);
        var before = new Dictionary<string, string>();
        foreach (var (name, path, _) in SixReads(venueId, eventId, ticketTypeId))
        {
            before[name] = await BodyAsync(await GetAsync(copy.Admin, path));
        }

        proxy.Cut();
        foreach (var (name, path, _) in SixReads(venueId, eventId, ticketTypeId))
        {
            for (var i = 0; i < 4; i++)
            {
                var response = await GetAsync(copy.Admin, path);
                response.StatusCode.ShouldBe(HttpStatusCode.OK, name);
                (await BodyAsync(response)).ShouldBe(before[name], name);
            }
        }

        copy.Meters.Count("cache.fallbacks").ShouldBeGreaterThan(0);
        (await copy.Admin.GetAsync("/health/ready")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_write_while_the_cache_is_cut_is_not_hidden_by_another_copy_once_the_epoch_period_passes()
    {
        var proxy = NewProxy();
        var writer = await StartCopyAsync(SettingsFor(proxy));
        var reader = await StartCopyAsync(SettingsFor(null));
        var (_, eventId, _) = await ArrangeAsync(writer.Admin);
        var first = await DataAsync(await reader.Admin.GetAsync($"/api/v1/events/{eventId}"));
        (await reader.Admin.GetAsync($"/api/v1/events/{eventId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var start = DateTimeOffset.UtcNow.AddDays(30);

        proxy.Cut();
        var updated = await writer.Admin.PutAsJsonAsync($"/api/v1/events/{eventId}", new { title = "Renamed while cut", description = (string?)null, startsAt = start, endsAt = start.AddHours(2), version = first["version"]!.GetValue<long>(), venueId = (Guid?)null });
        updated.StatusCode.ShouldBe(HttpStatusCode.OK, await updated.Content.ReadAsStringAsync());

        await Task.Delay(TimeSpan.FromMilliseconds(2500));
        var seen = await DataAsync(await reader.Admin.GetAsync($"/api/v1/events/{eventId}"));
        seen["title"]!.GetValue<string>().ShouldBe("Renamed while cut");
    }

    [Fact]
    public async Task After_the_cache_comes_back_the_breaker_closes_and_answers_come_from_it_again()
    {
        var proxy = NewProxy();
        var copy = await StartCopyAsync(SettingsFor(proxy));
        var (_, eventId, _) = await ArrangeAsync(copy.Admin);
        await GetAsync(copy.Admin, $"/api/v1/events/{eventId}");

        proxy.Cut();
        for (var i = 0; i < 5; i++)
        {
            await GetAsync(copy.Admin, $"/api/v1/events/{eventId}");
        }

        proxy.Restore();
        await Task.Delay(TimeSpan.FromMilliseconds(1500));
        copy.Meters.Clear();
        for (var i = 0; i < 5; i++)
        {
            await GetAsync(copy.Admin, $"/api/v1/events/{eventId}");
            if (copy.Meters.Count("cache.hits") > 0)
            {
                break;
            }

            await Task.Delay(300);
        }

        copy.Meters.Count("cache.hits").ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task A_damaged_kept_value_is_answered_from_the_database_and_replaced()
    {
        var (_, eventId, _) = await ArrangeAsync(Admin);
        var first = await BodyAsync(await GetAsync(Admin, $"/api/v1/events/{eventId}"));
        var keys = (await PostgresFixture.Current.RedisCliAsync("KEYS", $"*:event:{eventId}")).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var key = keys.ShouldHaveSingleItem();
        await PostgresFixture.Current.RedisCliAsync("SET", key, "garbage-without-separators");
        Meters.Clear();

        var second = await BodyAsync(await GetAsync(Admin, $"/api/v1/events/{eventId}"));

        second.ShouldBe(first);
        Meters.Count("cache.fallbacks", "reason=unreadable").ShouldBe(1);
        Meters.Clear();
        (await BodyAsync(await GetAsync(Admin, $"/api/v1/events/{eventId}"))).ShouldBe(first);
        Meters.Count("cache.hits").ShouldBe(1);
    }

    private RedisFaultProxy NewProxy()
    {
        var proxy = new RedisFaultProxy(PostgresFixture.Current.RedisConnectionString);
        _proxies.Add(proxy);
        return proxy;
    }

    private static Dictionary<string, string?> SettingsFor(RedisFaultProxy? proxy)
    {
        var settings = new Dictionary<string, string?>(Fast);
        if (proxy is not null)
        {
            settings["Cache:Redis:ConnectionString"] = proxy.Endpoint;
        }

        return settings;
    }
}
