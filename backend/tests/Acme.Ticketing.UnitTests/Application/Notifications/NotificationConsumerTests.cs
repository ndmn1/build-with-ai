using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Application.Notifications;
using Microsoft.Extensions.Options;
using static Acme.Ticketing.UnitTests.Application.Notifications.NotificationFixtures;

namespace Acme.Ticketing.UnitTests.Application.Notifications;

/// <summary>Research R121 planning rules (FR-1211, FR-1212, FR-1219). The consumer only plans rows; it sends nothing.</summary>
public sealed class NotificationConsumerTests
{
    private readonly Microsoft.Extensions.Time.Testing.FakeTimeProvider _clock = Clock();
    private readonly FakeStore _store;
    private readonly FakeSettings _settings = new();
    private readonly FakeContacts _contacts = new();
    private readonly FakeAlerts _alerts = new();
    private readonly FakeOrganizers _organizers = new();
    private readonly FakeAvailability _availability = new();
    private readonly NotificationTelemetry _telemetry = new();
    private readonly NotificationConsumer _consumer;

    public NotificationConsumerTests()
    {
        _store = new FakeStore();
        var options = Options.Create(NotificationFixtures.NewOptions());
        _consumer = new NotificationConsumer(
            _store, _settings, _contacts, _alerts, _organizers,
            new SoldOutTracker(_store, _availability, _clock), new DailyCapGate(_store, options, _clock), options, _telemetry, _clock);
    }

    private Task Handle(MessageEnvelope envelope) => _consumer.HandleAsync(envelope, TestContext.Current.CancellationToken);

    [Fact]
    public void It_is_named_notifications_and_binds_the_five_types()
    {
        _consumer.Name.ShouldBe("notifications");
        _consumer.Types.ShouldBe(["order.paid", "order.cancelled", "order.refunded", "order.expired", "event.changed"], ignoreOrder: true);
    }

    [Fact]
    public async Task A_paid_order_plans_one_email_confirmation_and_skips_sms_while_no_phone_exists()
    {
        _settings.Value = _settings.Value with { AttendeeSms = true };

        await Handle(Paid());

        var email = _store.Row("order-paid", "email");
        email.Status.ShouldBe("queued");
        email.RecipientKind.ShouldBe("attendee");
        email.RecipientRef.ShouldBe(FakeContent.OrderId.ToString());
        email.RecipientMasked.ShouldBe("b***@e***.com");
        email.EventMessageId.ShouldBe(MessageId);
        email.ToAddress.ShouldBeNull();
        email.ExpiresAt.ShouldBe(_clock.GetUtcNow().AddHours(24));
        var sms = _store.Row("order-paid", "sms");
        sms.Status.ShouldBe("skipped");
        sms.Reason.ShouldBe(ReasonCodes.NoContact);
    }

    [Fact]
    public async Task No_row_holds_a_full_address()
    {
        _alerts.Items.Add(Alert("u1", "jo@org.example", Sub("order-paid")));

        await Handle(Paid());

        _store.Rows.ShouldAllBe(r => !(r.RecipientMasked.Contains("buyer@example.com", StringComparison.Ordinal) || r.RecipientMasked.Contains("jo@org.example", StringComparison.Ordinal)));
        _store.Rows.ShouldAllBe(r => !r.RecipientRef.Contains('@', StringComparison.Ordinal) && r.DedupeKey.IndexOf('@', StringComparison.Ordinal) < 0);
    }

    [Fact]
    public async Task A_channel_the_organizer_has_not_enabled_gives_a_skipped_row()
    {
        _settings.Value = _settings.Value with { AttendeeEmail = false };

        await Handle(Paid());

        var row = _store.Row("order-paid", "email");
        row.Status.ShouldBe("skipped");
        row.Reason.ShouldBe(ReasonCodes.ChannelOff);
    }

    [Fact]
    public async Task A_buyer_without_a_valid_email_gives_a_no_contact_skip()
    {
        _contacts.Value = new AttendeeContact("not-an-email", null);

        await Handle(Paid());

        _store.Row("order-paid", "email").Reason.ShouldBe(ReasonCodes.NoContact);
    }

    [Fact]
    public async Task Erased_data_gives_a_data_erased_skip()
    {
        _contacts.Value = null;

        await Handle(Paid());

        var row = _store.Row("order-paid", "email");
        row.Status.ShouldBe("skipped");
        row.Reason.ShouldBe(ReasonCodes.DataErased);
    }

    [Fact]
    public async Task Notifications_switched_off_for_the_organizer_gives_a_skip_and_no_alerts()
    {
        _settings.Value = _settings.Value with { Enabled = false };
        _alerts.Items.Add(Alert("u1", "jo@org.example", Sub("order-paid")));

        await Handle(Paid());

        _store.Rows.Count.ShouldBe(1);
        _store.Rows[0].Status.ShouldBe("skipped");
        _store.Rows[0].Reason.ShouldBe(ReasonCodes.NotificationsOff);
    }

    [Fact]
    public async Task A_suspended_organizer_gives_a_skip_and_no_alerts()
    {
        _organizers.Active = false;
        _alerts.Items.Add(Alert("u1", "jo@org.example", Sub("order-paid")));

        await Handle(Paid());

        _store.Rows.Count.ShouldBe(1);
        _store.Rows[0].Reason.ShouldBe(ReasonCodes.OrganizerSuspended);
    }

    [Fact]
    public async Task Alerts_go_only_to_users_whose_subscription_matches_kind_and_channel()
    {
        _alerts.Items.Add(Alert("u-paid", "a@org.example", Sub("order-paid")));
        _alerts.Items.Add(Alert("u-refund", "b@org.example", Sub("order-refunded")));
        _alerts.Items.Add(Alert("u-sms", "c@org.example", Sub("order-paid", "sms")));
        _alerts.Items.Add(Alert("u-none", "d@org.example"));

        await Handle(Paid());

        var alerts = _store.Rows.Where(r => r.Kind == "alert-order-paid").ToList();
        alerts.Select(a => (a.RecipientRef, a.Channel)).ShouldBe([("u-paid", "email"), ("u-sms", "sms")], ignoreOrder: true);
        alerts.ShouldAllBe(a => a.RecipientKind == "user" && a.Status == "queued");
    }

    [Fact]
    public async Task A_subscriber_without_an_address_for_the_channel_gets_a_no_contact_skip()
    {
        _alerts.Items.Add(new AlertRecipient("u1", null, null, [Sub("order-paid", "email")]));

        await Handle(Paid());

        var row = _store.Rows.Single(r => r.Kind == "alert-order-paid");
        row.Status.ShouldBe("skipped");
        row.Reason.ShouldBe(ReasonCodes.NoContact);
    }

    [Theory]
    [InlineData("order.cancelled", "alert-order-cancelled", "order-cancelled")]
    [InlineData("order.refunded", "alert-order-refunded", "order-refunded")]
    [InlineData("order.expired", "alert-order-expired", "order-expired")]
    public async Task Other_order_events_plan_alerts_but_no_attendee_message(string type, string kind, string alertKind)
    {
        _alerts.Items.Add(Alert("u1", "a@org.example", Sub(alertKind)));

        await Handle(Envelope(type, new OrderEventData(FakeContent.OrderId, EventId, [])));

        _store.Rows.Select(r => r.Kind).ShouldBe([kind]);
    }

    [Fact]
    public async Task An_event_change_needs_overlapping_change_kinds_and_excludes_the_actor()
    {
        _alerts.Items.Add(Alert("u-price", "a@org.example", Sub("event-changed", "email", "price")));
        _alerts.Items.Add(Alert("u-title", "b@org.example", Sub("event-changed", "email", "title")));
        _alerts.Items.Add(Alert("u-all", "c@org.example", Sub("event-changed")));
        _alerts.Items.Add(Alert("u-actor", "d@org.example", Sub("event-changed")));

        await Handle(Envelope("event.changed", new EventChangedData(EventId, ["price", "dates"], "u-actor")));

        _store.Rows.Select(r => r.RecipientRef).ShouldBe(["u-price", "u-all"], ignoreOrder: true);
    }

    [Fact]
    public async Task Planning_the_same_event_twice_creates_one_row_per_recipient()
    {
        _alerts.Items.Add(Alert("u1", "a@org.example", Sub("order-paid")));

        await Handle(Paid());
        await Handle(Paid());

        _store.Rows.Count.ShouldBe(3); // attendee email, attendee sms (channel off), one alert
    }

    [Fact]
    public async Task A_cancelled_delivery_plans_nothing_more()
    {
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => _consumer.HandleAsync(Paid(), cancel.Token));
    }

    [Fact]
    public async Task An_event_that_is_not_an_order_or_change_event_plans_nothing()
    {
        await Handle(Envelope("checkin.admitted", new CheckInEventData(EventId, Guid.NewGuid(), null)));

        _store.Rows.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_planned_row_is_counted_by_status_and_reason_without_throwing()
    {
        using var listener = new System.Diagnostics.Metrics.MeterListener();
        var counts = new List<(string Status, string Reason)>();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter == _telemetry.Meter && instrument.Name == "notifications.messages")
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            counts.Add((tags.ToArray().Single(t => t.Key == "status").Value!.ToString()!, tags.ToArray().Single(t => t.Key == "reason").Value!.ToString()!));
        });
        listener.Start();
        _contacts.Value = null;

        await Handle(Paid());

        counts.ShouldContain(("skipped", "data-erased"));
    }
}
