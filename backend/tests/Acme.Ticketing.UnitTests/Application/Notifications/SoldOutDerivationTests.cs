using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Application.Notifications;
using Acme.Ticketing.Domain.DomainEvents;
using Microsoft.Extensions.Options;
using static Acme.Ticketing.UnitTests.Application.Notifications.NotificationFixtures;

namespace Acme.Ticketing.UnitTests.Application.Notifications;

/// <summary>Research R122: sold-out derived from live availability, insert-wins marks, reset on release or capacity change (FR-1222).</summary>
public sealed class SoldOutDerivationTests
{
    private static readonly Guid TicketType = Guid.Parse("77777777-1111-7111-8111-111111111111");

    private readonly Microsoft.Extensions.Time.Testing.FakeTimeProvider _clock = Clock();
    private readonly FakeStore _store;
    private readonly FakeAlerts _alerts = new();
    private readonly FakeAvailability _availability = new();
    private readonly NotificationConsumer _consumer;

    public SoldOutDerivationTests()
    {
        _store = new FakeStore();
        var options = Options.Create(NotificationFixtures.NewOptions());
        _consumer = new NotificationConsumer(
            _store, new FakeSettings(), new FakeContacts(), _alerts, new FakeOrganizers(),
            new SoldOutTracker(_store, _availability, _clock), new DailyCapGate(_store, options, _clock), options, new NotificationTelemetry(), _clock);
        _alerts.Items.Add(Alert("u1", "a@org.example", Sub("sold-out")));
        _alerts.Items.Add(Alert("u2", "b@org.example", Sub("order-paid")));
    }

    private Task Handle(MessageEnvelope envelope) => _consumer.HandleAsync(envelope, TestContext.Current.CancellationToken);

    [Fact]
    public async Task A_paid_order_that_takes_availability_to_zero_marks_it_and_plans_one_sold_out_alert()
    {
        _availability.Items.Add(new TicketTypeAvailability(TicketType, "General", 0));

        await Handle(Paid(TicketType));

        _store.Marks.ShouldBe([TicketType]);
        var alert = _store.Rows.Single(r => r.Kind == "alert-sold-out");
        alert.RecipientRef.ShouldBe("u1");
        alert.DedupeKey.ShouldContain("sold-out");
        alert.DedupeKey.ShouldEndWith(TicketType.ToString());
        _store.Rows.Count(r => r.Kind == "alert-order-paid").ShouldBe(1);
    }

    [Fact]
    public async Task The_same_event_again_or_a_later_paid_order_plans_nothing_more()
    {
        _availability.Items.Add(new TicketTypeAvailability(TicketType, "General", 0));

        await Handle(Paid(TicketType));
        await Handle(Paid(TicketType));
        await Handle(Paid(TicketType));

        _store.Rows.Count(r => r.Kind == "alert-sold-out").ShouldBe(1);
    }

    [Fact]
    public async Task Availability_above_zero_marks_nothing()
    {
        _availability.Items.Add(new TicketTypeAvailability(TicketType, "General", 3));

        await Handle(Paid(TicketType));

        _store.Marks.ShouldBeEmpty();
        _store.Rows.ShouldNotContain(r => r.Kind == "alert-sold-out");
    }

    [Theory]
    [InlineData("order.cancelled")]
    [InlineData("order.refunded")]
    [InlineData("order.expired")]
    public async Task A_released_order_deletes_the_mark_so_a_new_sold_out_alerts_again(string type)
    {
        _availability.Items.Add(new TicketTypeAvailability(TicketType, "General", 0));
        await Handle(Paid(TicketType));

        await Handle(Envelope(type, new OrderEventData(FakeContent.OrderId, EventId, [new TicketTypeQuantity(TicketType, 1)]), Guid.NewGuid()));
        _store.Marks.ShouldBeEmpty();
        await Handle(Paid(TicketType) with { MessageId = Guid.NewGuid() });

        _store.Rows.Count(r => r.Kind == "alert-sold-out").ShouldBe(2);
    }

    [Fact]
    public async Task A_capacity_change_that_restores_availability_deletes_the_mark()
    {
        _availability.Items.Add(new TicketTypeAvailability(TicketType, "General", 0));
        await Handle(Paid(TicketType));
        _store.Marks.Count.ShouldBe(1);

        _availability.Items[0] = _availability.Items[0] with { Available = 10 };
        await Handle(Envelope("event.changed", new EventChangedData(EventId, ["capacity"], "someone"), Guid.NewGuid()));

        _store.Marks.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_capacity_change_that_leaves_it_sold_out_keeps_the_mark()
    {
        _availability.Items.Add(new TicketTypeAvailability(TicketType, "General", 0));
        await Handle(Paid(TicketType));

        await Handle(Envelope("event.changed", new EventChangedData(EventId, ["capacity"], "someone"), Guid.NewGuid()));

        _store.Marks.Count.ShouldBe(1);
    }
}
