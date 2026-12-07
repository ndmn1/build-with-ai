using System.Text.Json;
using Acme.Ticketing.Application.Live;
using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Domain.DomainEvents;
using static Acme.Ticketing.UnitTests.Application.Live.LiveFixtures;

namespace Acme.Ticketing.UnitTests.Application.Live;

/// <summary>Research R130, contracts/live-hub.md: the shapes of the updates, oversize, inactive organizer, no personal data (FR-1225, FR-1229).</summary>
public sealed class LiveUpdateConsumerTests : IDisposable
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static readonly Guid TypeA = Guid.Parse("0193f1d2-0000-7000-8000-00000000aa01");
    private static readonly Guid TypeB = Guid.Parse("0193f1d2-0000-7000-8000-00000000aa02");
    private static readonly Guid OrderId = Guid.Parse("0193f1d2-0000-7000-8000-00000000bb01");

    private readonly Microsoft.Extensions.Time.Testing.FakeTimeProvider _clock = Clock();
    private readonly FakeLiveSender _sender = new();
    private readonly FakeLiveFigures _figures = new();
    private readonly FakeLiveOrganizers _organizers = new();
    private readonly LiveTelemetry _telemetry = new();
    private readonly LiveCoalescer _coalescer;
    private readonly LiveUpdateConsumer _consumer;

    public LiveUpdateConsumerTests() => (_coalescer, _consumer) = Build(Options());

    private (LiveCoalescer, LiveUpdateConsumer) Build(Microsoft.Extensions.Options.IOptions<LiveOptions> options)
    {
        var coalescer = new LiveCoalescer(_sender, _telemetry, new LiveState(), options, _clock);
        return (coalescer, new LiveUpdateConsumer(_figures, coalescer, _organizers, options, _telemetry, _clock));
    }

    public void Dispose()
    {
        _coalescer.Dispose();
        _telemetry.Dispose();
    }

    private Task Handle(string type, EventData data, LiveUpdateConsumer? consumer = null) =>
        (consumer ?? _consumer).HandleAsync(new MessageEnvelope(Guid.NewGuid(), "corr", type, 1, _clock.GetUtcNow(), Tenant, data), TestContext.Current.CancellationToken);

    private async Task<IReadOnlyList<LiveUpdate>> Flushed(int expected)
    {
        _clock.Advance(TimeSpan.FromMilliseconds(300));
        for (var i = 0; i < 200 && _sender.Count < expected; i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        return [.. _sender.Sent];
    }

    private static OrderEventData Order(params Guid[] types) => new(OrderId, EventId, [.. types.Select(t => new TicketTypeQuantity(t, 2))]);

    [Fact]
    public void It_is_named_live_updates_and_binds_all_seven_types()
    {
        _consumer.Name.ShouldBe("live-updates");
        _consumer.Types.ShouldBe(
            ["ticket.purchased", "order.paid", "order.cancelled", "order.refunded", "order.expired", "checkin.admitted", "event.changed"], ignoreOrder: true);
        _consumer.IsEnabled.ShouldBeTrue();
    }

    [Fact]
    public async Task A_paid_order_gives_one_availability_update_per_ticket_type_and_an_orders_update()
    {
        _figures.Types.Add(new TicketTypeFigure(TypeA, 5, 1, 94));
        _figures.Types.Add(new TicketTypeFigure(TypeB, 2, 0, 98));

        await Handle(DomainEventTypes.OrderPaid, Order(TypeA, TypeB));
        var sent = await Flushed(3);

        sent.Select(u => u.Kind).Order().ShouldBe(["availability", "availability", "orders"]);
        var availability = sent.Where(u => u.Kind == "availability").Select(u => (AvailabilityPayload)u.Payload).ToList();
        availability.Select(a => a.TicketTypes[0]).ShouldBe(
            [new TicketTypeFigure(TypeA, 5, 1, 94), new TicketTypeFigure(TypeB, 2, 0, 98)], ignoreOrder: true);
        availability.ShouldAllBe(a => a.EventId == EventId && a.AsOf == _clock.GetUtcNow() - TimeSpan.FromMilliseconds(300));
        var orders = (OrdersPayload)sent.Single(u => u.Kind == "orders").Payload;
        (orders.OrderId, orders.Change, orders.TicketCount, orders.EventId).ShouldBe((OrderId, "paid", 4, EventId));
    }

    [Theory]
    [InlineData(DomainEventTypes.OrderCancelled, "cancelled")]
    [InlineData(DomainEventTypes.OrderRefunded, "refunded")]
    [InlineData(DomainEventTypes.OrderExpired, "expired")]
    public async Task Each_order_outcome_names_its_change(string type, string change)
    {
        _figures.Types.Add(new TicketTypeFigure(TypeA, 0, 0, 100));

        await Handle(type, Order(TypeA));
        var sent = await Flushed(2);

        ((OrdersPayload)sent.Single(u => u.Kind == "orders").Payload).Change.ShouldBe(change);
    }

    [Fact]
    public async Task A_purchase_gives_availability_only()
    {
        _figures.Types.Add(new TicketTypeFigure(TypeA, 0, 2, 98));

        await Handle(DomainEventTypes.TicketPurchased, Order(TypeA));
        var sent = await Flushed(1);

        sent.Select(u => u.Kind).ShouldBe(["availability"]);
    }

    [Fact]
    public async Task An_admit_gives_the_attendance_count_of_the_event()
    {
        _figures.Admitted = 17;

        await Handle(DomainEventTypes.CheckInAdmitted, new CheckInEventData(EventId, Guid.NewGuid(), TypeA));
        var sent = await Flushed(1);

        var update = sent.Single();
        update.Kind.ShouldBe("check-ins");
        ((CheckInsPayload)update.Payload).Admitted.ShouldBe(17);
    }

    [Fact]
    public async Task An_event_change_names_its_kinds_and_adds_availability_for_price_or_capacity()
    {
        _figures.Types.Add(new TicketTypeFigure(TypeA, 1, 0, 9));

        await Handle(DomainEventTypes.EventChanged, new EventChangedData(EventId, [EventChangeKind.Capacity, EventChangeKind.Title], "user-1"));
        var sent = await Flushed(2);

        ((EventChangesPayload)sent.Single(u => u.Kind == "event-changes").Payload).Kinds.ShouldBe(["title", "capacity"]);
        sent.Count(u => u.Kind == "availability").ShouldBe(1);
    }

    [Fact]
    public async Task A_title_change_gives_no_availability_update()
    {
        _figures.Types.Add(new TicketTypeFigure(TypeA, 1, 0, 9));

        await Handle(DomainEventTypes.EventChanged, new EventChangedData(EventId, [EventChangeKind.Title], "user-1"));
        var sent = await Flushed(1);

        sent.Select(u => u.Kind).ShouldBe(["event-changes"]);
    }

    [Fact]
    public async Task An_update_over_the_size_limit_becomes_a_resync()
    {
        var (coalescer, consumer) = Build(Options(o => o.MaxUpdateBytes = 100));
        using (coalescer)
        {
            await Handle(DomainEventTypes.EventChanged, new EventChangedData(EventId, EventChangeKind.All, "user-1"), consumer);
            _clock.Advance(TimeSpan.FromMilliseconds(300));
            await Task.Delay(50, TestContext.Current.CancellationToken);
            _sender.Count.ShouldBeLessThan(1, "the oversize update is not sent");

            coalescer.ResyncOwedCount.ShouldBe(1);
            _clock.Advance(TimeSpan.FromSeconds(1));
            for (var i = 0; i < 200 && _sender.Resyncs.Count == 0; i++)
            {
                await Task.Delay(10, TestContext.Current.CancellationToken);
            }

            _sender.Resyncs.ShouldBe([Tenant]);
        }
    }

    [Fact]
    public async Task An_update_for_an_inactive_organizer_is_dropped()
    {
        _organizers.Active = false;
        _figures.Types.Add(new TicketTypeFigure(TypeA, 1, 0, 9));

        await Handle(DomainEventTypes.OrderPaid, Order(TypeA));
        _clock.Advance(TimeSpan.FromMilliseconds(300));
        await Task.Delay(50, TestContext.Current.CancellationToken);

        _sender.Count.ShouldBe(0);
        _coalescer.PendingCount.ShouldBe(0);
    }

    [Fact]
    public async Task No_payload_carries_a_name_email_phone_or_ticket_code()
    {
        _figures.Types.Add(new TicketTypeFigure(TypeA, 5, 1, 94));
        _figures.Admitted = 3;
        await Handle(DomainEventTypes.OrderPaid, Order(TypeA));
        await Handle(DomainEventTypes.CheckInAdmitted, new CheckInEventData(EventId, Guid.NewGuid(), TypeA));
        await Handle(DomainEventTypes.EventChanged, new EventChangedData(EventId, EventChangeKind.All, "user-1"));
        var sent = await Flushed(4);

        sent.Count.ShouldBe(4);
        foreach (var update in sent)
        {
            using var json = JsonDocument.Parse(JsonSerializer.Serialize(update.Payload, update.Payload.GetType(), Web));
            foreach (var name in PropertyNames(json.RootElement))
            {
                name.ShouldNotContain("name", Case.Insensitive);
                name.ShouldNotContain("email", Case.Insensitive);
                name.ShouldNotContain("phone", Case.Insensitive);
                name.ShouldNotContain("code", Case.Insensitive);
                name.ShouldNotContain("buyer", Case.Insensitive);
                name.ShouldNotContain("changedBy", Case.Insensitive);
            }
        }
    }

    private static IEnumerable<string> PropertyNames(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    yield return property.Name;
                    foreach (var inner in PropertyNames(property.Value))
                    {
                        yield return inner;
                    }
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    foreach (var inner in PropertyNames(item))
                    {
                        yield return inner;
                    }
                }

                break;
        }
    }
}
