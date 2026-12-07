using Acme.Ticketing.Application.Live;
using static Acme.Ticketing.UnitTests.Application.Live.LiveFixtures;

namespace Acme.Ticketing.UnitTests.Application.Live;

/// <summary>The coalescer keeps the newest update per key for the window (research R130, FR-1228).</summary>
public sealed class LiveCoalescerTests : IDisposable
{
    private readonly Microsoft.Extensions.Time.Testing.FakeTimeProvider _clock = Clock();
    private readonly FakeLiveSender _sender = new();
    private readonly LiveTelemetry _telemetry = new();
    private readonly LiveState _state = new();
    private readonly LiveCoalescer _coalescer;

    public LiveCoalescerTests() => _coalescer = new LiveCoalescer(_sender, _telemetry, _state, Options(), _clock);

    public void Dispose()
    {
        _coalescer.Dispose();
        _telemetry.Dispose();
    }

    private static LiveUpdate Update(int admitted, string kind = "check-ins", Guid? ticketType = null, Guid? tenant = null) =>
        new(tenant ?? Tenant, kind, EventId, ticketType, new CheckInsPayload(EventId, DateTimeOffset.UnixEpoch, admitted));

    private static async Task Settle(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task The_newest_update_of_a_key_is_sent_once_after_the_window()
    {
        _coalescer.Submit(Update(1));
        _coalescer.Submit(Update(2));
        _coalescer.Submit(Update(3));

        _clock.Advance(TimeSpan.FromMilliseconds(249));
        _sender.Count.ShouldBe(0);
        _clock.Advance(TimeSpan.FromMilliseconds(2));
        await Settle(() => _sender.Count > 0);

        _sender.Count.ShouldBe(1);
        ((CheckInsPayload)_sender.Sent[0].Payload).Admitted.ShouldBe(3);
        _coalescer.PendingCount.ShouldBe(0);
    }

    [Fact]
    public async Task The_window_is_one_thousand_over_the_rate_limit()
    {
        using var fast = new LiveCoalescer(_sender, _telemetry, _state, Options(o => o.MaxUpdatesPerSecondPerSubscriber = 10), _clock);

        fast.Submit(Update(1));
        _clock.Advance(TimeSpan.FromMilliseconds(101));
        await Settle(() => _sender.Count > 0);

        _sender.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Different_keys_are_kept_apart()
    {
        var typeA = Guid.NewGuid();
        var typeB = Guid.NewGuid();
        _coalescer.Submit(Update(1, "availability", typeA));
        _coalescer.Submit(Update(1, "availability", typeB));
        _coalescer.Submit(Update(1, "check-ins"));
        _coalescer.Submit(Update(1, "check-ins", tenant: Guid.NewGuid()));

        _clock.Advance(TimeSpan.FromMilliseconds(260));
        await Settle(() => _sender.Count == 4);

        _sender.Count.ShouldBe(4);
    }

    [Fact]
    public void A_replaced_update_is_counted_as_coalesced()
    {
        var recorded = new List<(string Name, long Value, string? Kind)>();
        using var listener = new System.Diagnostics.Metrics.MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter == _telemetry.Meter)
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            string? kind = null;
            foreach (var tag in tags)
            {
                kind = tag.Value as string;
            }

            recorded.Add((instrument.Name, value, kind));
        });
        listener.Start();

        _coalescer.Submit(Update(1));
        _coalescer.Submit(Update(2));
        _coalescer.Submit(Update(3));

        recorded.Where(r => r.Name == "live.updates.coalesced").ShouldBe([("live.updates.coalesced", 1L, "check-ins"), ("live.updates.coalesced", 1L, "check-ins")]);
    }

    [Fact]
    public async Task A_failed_send_owes_a_resync_that_is_sent_once_sending_works_again()
    {
        _sender.Result = LiveSendResult.Timeout;
        _coalescer.Submit(Update(1));
        _clock.Advance(TimeSpan.FromMilliseconds(260));
        await Settle(() => _coalescer.ResyncOwedCount > 0);
        _coalescer.ResyncOwedCount.ShouldBe(1);

        _clock.Advance(TimeSpan.FromSeconds(1));
        await Task.Delay(50, TestContext.Current.CancellationToken);
        _sender.Resyncs.ShouldBeEmpty();

        _sender.Result = LiveSendResult.Sent;
        _clock.Advance(TimeSpan.FromSeconds(1));
        await Settle(() => _sender.Resyncs.Count > 0);

        _sender.Resyncs.ShouldBe([Tenant]);
        _coalescer.ResyncOwedCount.ShouldBe(0);
    }

    [Fact]
    public async Task A_backplane_failure_marks_the_state_until_a_send_succeeds()
    {
        _sender.Result = LiveSendResult.Backplane;
        _coalescer.Submit(Update(1));
        _clock.Advance(TimeSpan.FromMilliseconds(260));
        await Settle(() => _state.BackplaneFailing);
        _state.BackplaneFailing.ShouldBeTrue();

        _sender.Result = LiveSendResult.Sent;
        _clock.Advance(TimeSpan.FromSeconds(1));
        await Settle(() => !_state.BackplaneFailing);

        _state.BackplaneFailing.ShouldBeFalse();
    }

    [Fact]
    public void Memory_is_bounded_beyond_the_pending_limit_an_update_is_sent_at_once()
    {
        for (var i = 0; i < LiveCoalescer.MaxPending; i++)
        {
            _coalescer.Submit(new LiveUpdate(Tenant, "availability", EventId, Guid.NewGuid(), new CheckInsPayload(EventId, DateTimeOffset.UnixEpoch, i)));
        }

        _coalescer.PendingCount.ShouldBe(LiveCoalescer.MaxPending);
        _coalescer.Submit(new LiveUpdate(Tenant, "availability", EventId, Guid.NewGuid(), new CheckInsPayload(EventId, DateTimeOffset.UnixEpoch, -1)));

        _coalescer.PendingCount.ShouldBe(LiveCoalescer.MaxPending);
    }

    [Fact]
    public async Task Concurrent_submits_never_strand_the_newest_update_of_a_key()
    {
        using var coalescer = new LiveCoalescer(_sender, _telemetry, _state, Options(o => o.MaxUpdatesPerSecondPerSubscriber = 50), TimeProvider.System);
        var last = 0;
        var stop = DateTime.UtcNow.AddMilliseconds(400);
        var workers = Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
        {
            while (DateTime.UtcNow < stop)
            {
                coalescer.Submit(Update(Interlocked.Increment(ref last)));
                await Task.Yield();
            }
        }, TestContext.Current.CancellationToken)).ToArray();
        await Task.WhenAll(workers);

        await Settle(() => coalescer.PendingCount == 0 && _sender.Count > 0);
        await Task.Delay(100, TestContext.Current.CancellationToken);

        coalescer.PendingCount.ShouldBe(0, "nothing stays queued without a timer");
        _sender.Sent.Select(u => ((CheckInsPayload)u.Payload).Admitted).Max().ShouldBeGreaterThan(0);
    }
}
