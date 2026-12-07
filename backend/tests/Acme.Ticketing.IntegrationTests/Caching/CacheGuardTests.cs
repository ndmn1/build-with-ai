using Acme.Ticketing.Application.Caching;
using Acme.Ticketing.Infrastructure.Caching;
using Acme.Ticketing.Infrastructure.Resilience;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Acme.Ticketing.IntegrationTests.Caching;

/// <summary>Circuit breaker: consecutive failures open it, one probe after the open period closes or reopens it (R103).</summary>
public sealed class CircuitBreakerTests
{
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.Parse("2026-12-05T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));

    private CircuitBreaker NewBreaker(int failures = 3, int openSeconds = 10) =>
        new(Options.Create(new CacheOptions { Enabled = true, Breaker = new CacheBreakerOptions { FailuresBeforeOpen = failures, OpenSeconds = openSeconds } }), _clock);

    [Fact]
    public void It_opens_after_the_configured_number_of_consecutive_failures()
    {
        var breaker = NewBreaker();

        breaker.RecordFailure().ShouldBeFalse();
        breaker.RecordFailure().ShouldBeFalse();
        breaker.TryAcquire().ShouldBeTrue();
        breaker.RecordFailure().ShouldBeTrue();

        breaker.IsOpen.ShouldBeTrue();
        breaker.TryAcquire().ShouldBeFalse();
    }

    [Fact]
    public void A_success_resets_the_count()
    {
        var breaker = NewBreaker();
        breaker.RecordFailure();
        breaker.RecordFailure();
        breaker.RecordSuccess().ShouldBeFalse();

        breaker.RecordFailure().ShouldBeFalse();
        breaker.RecordFailure().ShouldBeFalse();
        breaker.IsOpen.ShouldBeFalse();
    }

    [Fact]
    public void After_the_open_period_exactly_one_probe_is_let_through()
    {
        var breaker = NewBreaker();
        for (var i = 0; i < 3; i++)
        {
            breaker.RecordFailure();
        }

        _clock.Advance(TimeSpan.FromSeconds(9));
        breaker.TryAcquire().ShouldBeFalse();
        _clock.Advance(TimeSpan.FromSeconds(1));

        breaker.TryAcquire().ShouldBeTrue();
        breaker.State.ShouldBe(CircuitState.HalfOpen);
        breaker.TryAcquire().ShouldBeFalse();
    }

    [Fact]
    public void A_successful_probe_closes_the_circuit()
    {
        var breaker = NewBreaker();
        for (var i = 0; i < 3; i++)
        {
            breaker.RecordFailure();
        }

        _clock.Advance(TimeSpan.FromSeconds(10));
        breaker.TryAcquire().ShouldBeTrue();

        breaker.RecordSuccess().ShouldBeTrue();
        breaker.State.ShouldBe(CircuitState.Closed);
        breaker.TryAcquire().ShouldBeTrue();
    }

    [Fact]
    public void A_failed_probe_reopens_the_circuit_for_a_full_period()
    {
        var breaker = NewBreaker();
        for (var i = 0; i < 3; i++)
        {
            breaker.RecordFailure();
        }

        _clock.Advance(TimeSpan.FromSeconds(10));
        breaker.TryAcquire().ShouldBeTrue();

        breaker.RecordFailure().ShouldBeTrue();
        breaker.State.ShouldBe(CircuitState.Open);
        _clock.Advance(TimeSpan.FromSeconds(9));
        breaker.TryAcquire().ShouldBeFalse();
        _clock.Advance(TimeSpan.FromSeconds(1));
        breaker.TryAcquire().ShouldBeTrue();
    }
}

/// <summary>The guard turns every provider failure into a reason, honours the waiting limit and distrusts the epoch (R101, R103).</summary>
public sealed class CacheGuardTests
{
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.Parse("2026-12-05T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
    private readonly FakeEpochStore _store = new();
    private readonly CacheEpoch _epoch;
    private readonly CircuitBreaker _breaker;
    private readonly CacheGuard _guard;

    public CacheGuardTests()
    {
        var options = Options.Create(new CacheOptions { Enabled = true, OperationTimeoutMilliseconds = 200, Breaker = new CacheBreakerOptions { FailuresBeforeOpen = 2, OpenSeconds = 10 } });
        _epoch = new CacheEpoch(_store, options, _clock);
        _breaker = new CircuitBreaker(options, _clock);
        _guard = new CacheGuard(_breaker, _epoch, options, _clock, new LogRateLimiter(_clock), NullLogger<CacheGuard>.Instance);
    }

    [Fact]
    public async Task A_successful_call_returns_its_value()
    {
        var result = await _guard.RunAsync(() => Task.FromResult(42), null, CancellationToken.None);

        result.Succeeded.ShouldBeTrue();
        result.Value.ShouldBe(42);
    }

    [Fact]
    public async Task A_provider_exception_becomes_the_error_reason()
    {
        var result = await _guard.RunAsync<int>(() => throw new InvalidOperationException("boom"), null, CancellationToken.None);

        result.Succeeded.ShouldBeFalse();
        result.Reason.ShouldBe(FallbackReason.Error);
    }

    [Fact]
    public async Task A_call_that_outlasts_the_waiting_limit_becomes_the_timeout_reason()
    {
        var pending = new TaskCompletionSource<int>();
        var call = _guard.RunAsync(() => pending.Task, null, CancellationToken.None).AsTask();

        _clock.Advance(TimeSpan.FromMilliseconds(250));
        var result = await call;

        result.Succeeded.ShouldBeFalse();
        result.Reason.ShouldBe(FallbackReason.Timeout);
    }

    [Fact]
    public async Task The_callers_own_cancellation_is_rethrown_not_counted_as_a_failure()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(async () => await _guard.RunAsync(() => Task.FromResult(1), null, cts.Token));

        _breaker.IsOpen.ShouldBeFalse();
    }

    [Fact]
    public async Task After_enough_failures_calls_are_refused_without_running_the_operation()
    {
        for (var i = 0; i < 2; i++)
        {
            await _guard.RunAsync<int>(() => throw new InvalidOperationException(), null, CancellationToken.None);
        }

        var ran = false;
        var result = await _guard.RunAsync(
            () =>
            {
                ran = true;
                return Task.FromResult(1);
            },
            null,
            CancellationToken.None);

        ran.ShouldBeFalse();
        result.Reason.ShouldBe(FallbackReason.CircuitOpen);
    }

    [Fact]
    public async Task A_failure_makes_the_epoch_be_read_again_before_its_next_use()
    {
        (await _epoch.CurrentAsync(CancellationToken.None)).ShouldBe(0);
        var reads = _store.Reads;
        (await _epoch.CurrentAsync(CancellationToken.None)).ShouldBe(0);
        _store.Reads.ShouldBe(reads);

        await _guard.RunAsync<int>(() => throw new InvalidOperationException(), null, CancellationToken.None);
        await _epoch.CurrentAsync(CancellationToken.None);

        _store.Reads.ShouldBe(reads + 1);
    }

    [Fact]
    public async Task A_probe_that_closes_the_circuit_distrusts_the_epoch()
    {
        for (var i = 0; i < 2; i++)
        {
            await _guard.RunAsync<int>(() => throw new InvalidOperationException(), null, CancellationToken.None);
        }

        await _epoch.CurrentAsync(CancellationToken.None);
        var reads = _store.Reads;
        _clock.Advance(TimeSpan.FromSeconds(10));

        (await _guard.RunAsync(() => Task.FromResult(1), null, CancellationToken.None)).Succeeded.ShouldBeTrue();
        await _epoch.CurrentAsync(CancellationToken.None);

        _store.Reads.ShouldBe(reads + 1);
    }
}

/// <summary>The epoch is read at most every EpochCheckSeconds, raised on demand, and a failed raise stays pending until it succeeds (R101).</summary>
public sealed class CacheEpochTests
{
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.Parse("2026-12-05T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
    private readonly FakeEpochStore _store = new();
    private readonly CacheEpoch _epoch;

    public CacheEpochTests() =>
        _epoch = new CacheEpoch(_store, Options.Create(new CacheOptions { Enabled = true, EpochCheckSeconds = 2 }), _clock);

    [Fact]
    public async Task The_first_use_reads_the_store_and_later_uses_inside_the_period_do_not()
    {
        (await _epoch.CurrentAsync(CancellationToken.None)).ShouldBe(0);
        (await _epoch.CurrentAsync(CancellationToken.None)).ShouldBe(0);

        _store.Reads.ShouldBe(1);
    }

    [Fact]
    public async Task After_the_period_the_store_is_read_again_and_a_change_by_another_copy_is_seen()
    {
        await _epoch.CurrentAsync(CancellationToken.None);
        await _store.RaiseAsync(CancellationToken.None);
        (await _epoch.CurrentAsync(CancellationToken.None)).ShouldBe(0);

        _clock.Advance(TimeSpan.FromSeconds(2));

        (await _epoch.CurrentAsync(CancellationToken.None)).ShouldBe(1);
    }

    [Fact]
    public async Task Raising_adopts_the_new_value_at_once()
    {
        await _epoch.CurrentAsync(CancellationToken.None);

        (await _epoch.RaiseAsync(CancellationToken.None)).ShouldBeTrue();

        (await _epoch.CurrentAsync(CancellationToken.None)).ShouldBe(1);
        _epoch.BumpPending.ShouldBeFalse();
    }

    [Fact]
    public async Task A_failed_raise_is_pending_and_the_epoch_is_unknown_until_a_retry_succeeds()
    {
        await _epoch.CurrentAsync(CancellationToken.None);
        _store.Failing = true;

        (await _epoch.RaiseAsync(CancellationToken.None)).ShouldBeFalse();

        _epoch.BumpPending.ShouldBeTrue();
        (await _epoch.CurrentAsync(CancellationToken.None)).ShouldBeNull();

        _store.Failing = false;
        _clock.Advance(TimeSpan.FromSeconds(1));

        (await _epoch.CurrentAsync(CancellationToken.None)).ShouldNotBeNull();
        _epoch.BumpPending.ShouldBeFalse();
    }

    [Fact]
    public async Task When_the_store_cannot_be_read_the_epoch_is_unknown_not_an_exception()
    {
        _store.Failing = true;

        (await _epoch.CurrentAsync(CancellationToken.None)).ShouldBeNull();
    }
}
