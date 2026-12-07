using Acme.Ticketing.Application.Notifications;
using Microsoft.Extensions.Options;
using static Acme.Ticketing.UnitTests.Application.Notifications.NotificationFixtures;

namespace Acme.Ticketing.UnitTests.Application.Notifications;

/// <summary>Research R127: per organizer per UTC day, atomic, over the limit is a counted skip (FR-1222).</summary>
public sealed class DailyCapTests
{
    private readonly Microsoft.Extensions.Time.Testing.FakeTimeProvider _clock = new(new DateTimeOffset(2027, 1, 10, 23, 59, 0, TimeSpan.Zero));
    private readonly FakeStore _store;
    private readonly FakeAlerts _alerts = new();
    private readonly NotificationConsumer _consumer;
    private readonly DailyCapGate _gate;

    public DailyCapTests()
    {
        _store = new FakeStore();
        var options = Options.Create(NotificationFixtures.NewOptions(o => o.DailyCapPerOrganizer = 2));
        _gate = new DailyCapGate(_store, options, _clock);
        _consumer = new NotificationConsumer(
            _store, new FakeSettings(), new FakeContacts(), _alerts, new FakeOrganizers(),
            new SoldOutTracker(_store, new FakeAvailability(), _clock), _gate, options, new NotificationTelemetry(), _clock);
    }

    [Fact]
    public async Task The_gate_admits_up_to_the_cap_then_refuses()
    {
        (await _gate.TryAdmitAsync(TestContext.Current.CancellationToken)).ShouldBeTrue();
        (await _gate.TryAdmitAsync(TestContext.Current.CancellationToken)).ShouldBeTrue();
        (await _gate.TryAdmitAsync(TestContext.Current.CancellationToken)).ShouldBeFalse();

        _store.Counts[new DateOnly(2027, 1, 10)].ShouldBe(2);
    }

    [Fact]
    public async Task The_count_starts_again_at_midnight_utc()
    {
        await _gate.TryAdmitAsync(TestContext.Current.CancellationToken);
        await _gate.TryAdmitAsync(TestContext.Current.CancellationToken);

        _clock.Advance(TimeSpan.FromMinutes(2));

        (await _gate.TryAdmitAsync(TestContext.Current.CancellationToken)).ShouldBeTrue();
        _store.Counts[new DateOnly(2027, 1, 11)].ShouldBe(1);
    }

    [Fact]
    public async Task Rows_over_the_cap_are_skipped_with_daily_cap_and_skipped_rows_do_not_count()
    {
        _alerts.Items.Add(Alert("u1", "a@org.example", Sub("order-paid")));
        _alerts.Items.Add(Alert("u2", "b@org.example", Sub("order-paid")));

        await _consumer.HandleAsync(Paid(), TestContext.Current.CancellationToken);

        // attendee email (1), attendee sms is channel-off (does not count), alert u1 (2), alert u2 over the cap.
        _store.Row("order-paid", "email").Status.ShouldBe("queued");
        _store.Rows.Single(r => r.RecipientRef == "u1").Status.ShouldBe("queued");
        var over = _store.Rows.Single(r => r.RecipientRef == "u2");
        over.Status.ShouldBe("skipped");
        over.Reason.ShouldBe(ReasonCodes.DailyCap);
        _store.Counts[new DateOnly(2027, 1, 10)].ShouldBe(2);
    }
}
