using Acme.Ticketing.Application.Caching;
using Acme.Ticketing.Application.Common;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.UnitTests.Application.Caching;

/// <summary>Research R100, R105, FR-1109 to FR-1113: hit, miss, fallback, single-flight and the cases that replace an unusable answer.</summary>
public sealed class CachedReaderTests : IDisposable
{
    private static readonly Guid Tenant = Guid.Parse("0193f1d2-0000-7000-8000-000000000001");
    private static readonly CacheEntryKey Key = CacheKeys.Event(Tenant, Guid.Parse("0193f3b0-2a1b-7c3d-8e4f-5a6b7c8d9e01"));

    private readonly FakeReadCache _cache = new();
    private readonly CacheTelemetry _telemetry = new();
    private readonly MeterCapture _meter;
    private readonly SingleFlight _flights = new();
    private readonly CacheOptions _options = new() { Enabled = true, TtlSeconds = 120 };

    public CachedReaderTests() => _meter = new MeterCapture(_telemetry);

    public void Dispose()
    {
        _meter.Dispose();
        _telemetry.Dispose();
    }

    private CachedReader Reader() => new(_cache, _flights, _telemetry, Options.Create(_options));

    [Fact]
    public async Task A_hit_decodes_and_returns_without_calling_the_loader()
    {
        var reader = Reader();
        await reader.ReadAsync(Key, _ => Task.FromResult(new Sample(1, "one")), CancellationToken.None);
        var calls = 0;

        var answer = await reader.ReadAsync(Key, _ => { calls++; return Task.FromResult(new Sample(2, "two")); }, CancellationToken.None);

        answer.ShouldBe(new Sample(1, "one"));
        calls.ShouldBe(0);
        _meter.Count("cache.hits").ShouldBe(1);
        _meter.Count("cache.misses").ShouldBe(1);
    }

    [Fact]
    public async Task A_miss_loads_once_and_stores_with_the_configured_ttl()
    {
        var calls = 0;

        var answer = await Reader().ReadAsync(Key, _ => { calls++; return Task.FromResult(new Sample(1, "one")); }, CancellationToken.None);

        answer.ShouldBe(new Sample(1, "one"));
        calls.ShouldBe(1);
        _cache.Stores.ShouldHaveSingleItem().Ttl.ShouldBe(TimeSpan.FromSeconds(120));
        _cache.Stores[0].Ttl.ShouldBeGreaterThan(TimeSpan.Zero);
    }

    [Theory]
    [InlineData(FallbackReason.Timeout, "timeout")]
    [InlineData(FallbackReason.CircuitOpen, "circuit-open")]
    [InlineData(FallbackReason.Error, "error")]
    [InlineData(FallbackReason.EpochPending, "epoch-pending")]
    public async Task An_unavailable_cache_loads_from_the_loader_counts_the_reason_and_still_tries_to_store(FallbackReason reason, string tag)
    {
        _cache.UnavailableReason = reason;

        var answer = await Reader().ReadAsync(Key, _ => Task.FromResult(new Sample(1, "one")), CancellationToken.None);

        answer.ShouldBe(new Sample(1, "one"));
        _meter.Lines.ShouldContain($"cache.fallbacks:kind=event,reason={tag}:1");
        _meter.Count("cache.hits").ShouldBe(0);
        _meter.Count("cache.misses").ShouldBe(0);
    }

    [Theory]
    [InlineData("wrong-shape|{\"id\":9,\"name\":\"old\"}", "shape-mismatch")]
    [InlineData("nothing-to-split", "unreadable")]
    [InlineData("SHAPE|null", "unreadable")]
    [InlineData("SHAPE|{not json", "unreadable")]
    public async Task An_unusable_value_is_a_fallback_that_is_replaced(string value, string reason)
    {
        var reader = Reader();
        await reader.ReadAsync(Key, _ => Task.FromResult(new Sample(1, "one")), CancellationToken.None);
        var token = _cache.ValueOf(Key)![..(_cache.ValueOf(Key)!.IndexOf('|', StringComparison.Ordinal))];
        _cache.Put(Key, $"{token}|{value.Replace("SHAPE", ShapeVersion.Of<Sample>(), StringComparison.Ordinal)}");

        var answer = await reader.ReadAsync(Key, _ => Task.FromResult(new Sample(2, "fresh")), CancellationToken.None);

        answer.ShouldBe(new Sample(2, "fresh"));
        _meter.Lines.ShouldContain($"cache.fallbacks:kind=event,reason={reason}:1");
        (await reader.ReadAsync(Key, _ => Task.FromResult(new Sample(3, "never")), CancellationToken.None)).ShouldBe(new Sample(2, "fresh"));
    }

    [Fact]
    public async Task Loader_exceptions_pass_through_and_store_nothing()
    {
        var reader = Reader();

        await Should.ThrowAsync<NotFoundException>(() => reader.ReadAsync<Sample>(Key, _ => throw NotFoundException.For("event", Guid.NewGuid()), CancellationToken.None));

        _cache.Stores.ShouldBeEmpty();
    }

    [Fact]
    public async Task One_hundred_concurrent_reads_run_the_loader_once()
    {
        var gate = new TaskCompletionSource();
        var calls = 0;
        var reader = Reader();

        Task<Sample> Read() => reader.ReadAsync(
            Key,
            async _ =>
            {
                Interlocked.Increment(ref calls);
                await gate.Task;
                return new Sample(1, "one");
            },
            CancellationToken.None);

        var reads = Enumerable.Range(0, 100).Select(_ => Task.Run(Read)).ToList();
        await Task.Delay(200);
        gate.SetResult();
        await Task.WhenAll(reads);

        calls.ShouldBe(1);
        reads.ShouldAllBe(r => r.Result == new Sample(1, "one"));
    }

    [Fact]
    public async Task A_call_after_the_token_changed_starts_its_own_load()
    {
        var gate = new TaskCompletionSource();
        var calls = 0;
        var reader = Reader();
        var first = Task.Run(() => reader.ReadAsync(Key, async _ => { Interlocked.Increment(ref calls); await gate.Task; return new Sample(1, "old"); }, CancellationToken.None));
        await Task.Delay(100);

        // a write replaces the scope token while the first load is still running
        await _cache.InvalidateAsync([Key.Scope], CancellationToken.None);
        var second = await reader.ReadAsync(Key, _ => { Interlocked.Increment(ref calls); return Task.FromResult(new Sample(2, "new")); }, CancellationToken.None);
        gate.SetResult();
        await first;

        second.ShouldBe(new Sample(2, "new"));
        calls.ShouldBe(2);
    }

    [Fact]
    public async Task A_failed_leader_makes_the_waiters_load_again_at_most_twice_in_all()
    {
        // The second load is held until the woken waiters have all elected again; a load that ends before that leaves its flight, and
        // a waiter that elects after it is a new leader by design. Holding it makes the count deterministic.
        var firstGate = new TaskCompletionSource();
        var secondGate = new TaskCompletionSource();
        var calls = 0;
        var reader = Reader();

        Task<Sample> Read() => reader.ReadAsync(
            Key,
            async _ =>
            {
                var call = Interlocked.Increment(ref calls);
                if (call == 1)
                {
                    await firstGate.Task;
                    throw new InvalidOperationException("the first load fails");
                }

                await secondGate.Task;
                return new Sample(1, "one");
            },
            CancellationToken.None);

        var leader = Task.Run(Read);
        await WaitUntil(() => Volatile.Read(ref calls) == 1);
        var waiters = Enumerable.Range(0, 20).Select(_ => Task.Run(Read)).ToList();
        await Task.Delay(100);
        firstGate.SetResult();

        await Should.ThrowAsync<InvalidOperationException>(() => leader);
        await WaitUntil(() => Volatile.Read(ref calls) == 2);
        for (var idle = 0; idle < 50; idle++)
        {
            while (ThreadPool.PendingWorkItemCount > 0)
            {
                await Task.Yield();
            }

            await Task.Yield();
        }

        secondGate.SetResult();
        await Task.WhenAll(waiters);
        calls.ShouldBe(2);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            DateTime.UtcNow.ShouldBeLessThan(deadline);
            await Task.Delay(5);
        }
    }

    [Fact]
    public async Task A_cancelled_leader_does_not_fail_the_waiters()
    {
        using var cancel = new CancellationTokenSource();
        var gate = new TaskCompletionSource();
        var reader = Reader();
        var leader = Task.Run(() => reader.ReadAsync(Key, async ct => { await gate.Task.WaitAsync(ct); return new Sample(1, "one"); }, cancel.Token));
        await Task.Delay(100);
        var waiter = Task.Run(() => reader.ReadAsync(Key, _ => Task.FromResult(new Sample(1, "one")), CancellationToken.None));
        await Task.Delay(100);

        await cancel.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => leader);
        (await waiter).ShouldBe(new Sample(1, "one"));
    }

    [Fact]
    public async Task A_callers_own_cancellation_is_rethrown()
    {
        using var cancel = new CancellationTokenSource();
        _cache.BeforeLookup = () => throw new OperationCanceledException(cancel.Token);

        await Should.ThrowAsync<OperationCanceledException>(() => Reader().ReadAsync(Key, _ => Task.FromResult(new Sample(1, "one")), cancel.Token));
    }

    [Fact]
    public async Task A_page_result_round_trips()
    {
        var reader = Reader();
        var page = new PagedResult<Sample>([new Sample(1, "one"), new Sample(2, "two")], 1, 20, 2);
        await reader.ReadAsync(Key, _ => Task.FromResult(page), CancellationToken.None);

        var again = await reader.ReadAsync<PagedResult<Sample>>(Key, _ => throw new InvalidOperationException("not expected"), CancellationToken.None);

        again.Items.ShouldBe(page.Items);
        again.TotalCount.ShouldBe(2);
        again.TotalPages.ShouldBe(1);
    }

    private sealed record Sample(int Id, string Name);
}
