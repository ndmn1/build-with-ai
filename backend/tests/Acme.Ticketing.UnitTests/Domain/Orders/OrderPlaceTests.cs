using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Orders;
using static Acme.Ticketing.UnitTests.Domain.Orders.OrderTestData;

namespace Acme.Ticketing.UnitTests.Domain.Orders;

/// <summary>data-model.md "State transitions" <c>Place</c>: FR-301 to FR-303 and FR-331 (T021).</summary>
public sealed class OrderPlaceTests
{
    [Fact]
    public void Placing_copies_names_and_prices_totals_the_lines_and_holds_the_tickets()
    {
        var owner = NewEvent();
        var general = AddType(owner, price: 25m);
        var vip = AddType(owner, "VIP", price: 80.50m);

        var order = Place(owner, [new OrderLineRequest(general.Id, 3), new OrderLineRequest(vip.Id, 2)]);

        order.Status.ShouldBe(OrderStatus.AwaitingPayment);
        order.EventId.ShouldBe(owner.Id);
        order.AttendeeId.ShouldBe("attendee-1");
        order.RequestKey.ShouldBe("key-1");
        order.Currency.ShouldBe("EUR");
        order.Total.ShouldBe(236.00m);
        order.Total.ToString(System.Globalization.CultureInfo.InvariantCulture).ShouldBe("236.00");
        order.TicketCount.ShouldBe(5);
        order.PlacedAt.ShouldBe(Now);
        order.HoldExpiresAt.ShouldBe(Now.AddMinutes(HoldMinutes));
        order.PaymentGraceEndsAt.ShouldBeNull();
        order.Tickets.ShouldBeEmpty();
        order.BuyerName.ShouldBe("Ada Attendee");
        order.BuyerEmail.ShouldBe("Ada@Example.com");
        order.BuyerEmailNormalized.ShouldBe("ada@example.com");

        var lines = order.Lines.ToList();
        lines.Count.ShouldBe(2);
        lines.ShouldContain(l => l.TicketTypeId == general.Id && l.TicketTypeName == "General admission" && l.UnitPrice == 25.00m && l.Quantity == 3 && l.LineTotal == 75.00m);
        lines.ShouldContain(l => l.TicketTypeId == vip.Id && l.TicketTypeName == "VIP" && l.UnitPrice == 80.50m && l.Quantity == 2 && l.LineTotal == 161.00m);
    }

    [Fact]
    public void Placing_raises_one_placed_entry_without_buyer_data()
    {
        var (order, _) = Awaiting();

        var entry = AuditOf(order).ShouldHaveSingleItem();
        entry.Action.ShouldBe("order.placed");
        entry.BySystem.ShouldBeFalse();
        entry.Changes.Select(c => (c.Field, c.OldValue, c.NewValue)).ShouldBe(
        [
            ("status", null, "awaitingPayment"),
            ("total", null, "75.00"),
            ("currency", null, "EUR"),
            ("ticketCount", null, "3"),
            ("eventId", null, order.EventId.ToString()),
        ]);
        // the event id is a random Guid whose hex digits can spell "ada", so it is not a buyer value
        entry.Changes.ShouldNotContain(c => c.Field != "eventId" && c.NewValue != null && (c.NewValue.Contains("Ada", StringComparison.OrdinalIgnoreCase) || c.NewValue.Contains('@')));
    }

    [Fact]
    public void A_zero_total_order_is_paid_at_once_with_one_ticket_per_admission_and_no_hold()
    {
        var owner = NewEvent();
        var free = AddType(owner, "Free entry", price: 0m);

        var order = Place(owner, [new OrderLineRequest(free.Id, 3)]);

        order.Status.ShouldBe(OrderStatus.Paid);
        order.Total.ShouldBe(0m);
        order.HoldExpiresAt.ShouldBeNull();
        order.PaidAt.ShouldBe(Now);
        order.Tickets.Count.ShouldBe(3);
        order.Tickets.Select(t => t.Code).Distinct().Count().ShouldBe(3);
        order.Tickets.ShouldAllBe(t => t.Status == TicketStatus.Valid && t.EventId == owner.Id && t.OrderId == order.Id);
        order.Payments.ShouldBeEmpty();
        AuditOf(order).Select(e => e.Action).ShouldBe(["order.placed", "order.paid"]);
        AuditOf(order)[0].Changes[0].NewValue.ShouldBe("paid");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(11)]
    public void An_order_needs_1_to_10_lines(int count)
    {
        var owner = NewEvent();
        var lines = Enumerable.Range(0, count).Select(i => new OrderLineRequest(AddType(owner, $"Type {i}", quantity: 10).Id, 1)).ToList();

        var error = Should.Throw<DomainValidationException>(() => Place(owner, lines));

        error.Field.ShouldBe("lines");
    }

    [Fact]
    public void More_than_the_ticket_limit_is_refused_on_lines()
    {
        var owner = NewEvent();
        var type = AddType(owner);

        var error = Should.Throw<DomainValidationException>(() => Place(owner, [new OrderLineRequest(type.Id, 11)]));

        error.Field.ShouldBe("lines");
        error.Message.ShouldBe("An order can have at most 10 tickets.");
    }

    [Fact]
    public void A_quantity_of_0_is_refused_on_its_line()
    {
        var owner = NewEvent();
        var a = AddType(owner, "A");
        var b = AddType(owner, "B");

        var error = Should.Throw<DomainValidationException>(() => Place(owner, [new OrderLineRequest(a.Id, 1), new OrderLineRequest(b.Id, 0)]));

        error.Field.ShouldBe("lines[1].quantity");
    }

    [Fact]
    public void A_repeated_ticket_type_is_refused_on_the_repeat()
    {
        var owner = NewEvent();
        var a = AddType(owner, "A");

        var error = Should.Throw<DomainValidationException>(() => Place(owner, [new OrderLineRequest(a.Id, 1), new OrderLineRequest(a.Id, 1)]));

        error.Field.ShouldBe("lines[1].ticketTypeId");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_blank_buyer_name_is_refused(string name)
    {
        var (_, type, owner) = Arrange();

        Should.Throw<DomainValidationException>(() => Place(owner, [new OrderLineRequest(type.Id, 1)], buyerName: name)).Field.ShouldBe("buyerName");
    }

    [Fact]
    public void A_buyer_name_of_201_characters_is_refused_and_200_is_accepted()
    {
        var (_, type, owner) = Arrange();

        Should.Throw<DomainValidationException>(() => Place(owner, [new OrderLineRequest(type.Id, 1)], buyerName: new string('n', 201))).Field.ShouldBe("buyerName");
        Place(owner, [new OrderLineRequest(type.Id, 1)], buyerName: $"  {new string('n', 200)}  ").BuyerName.Length.ShouldBe(200);
    }

    [Theory]
    [InlineData("not-an-email")]
    [InlineData("ada@")]
    [InlineData("@example.com")]
    [InlineData("ada@example")]
    [InlineData("")]
    public void An_invalid_buyer_email_is_refused(string email)
    {
        var (_, type, owner) = Arrange();

        Should.Throw<DomainValidationException>(() => Place(owner, [new OrderLineRequest(type.Id, 1)], buyerEmail: email)).Field.ShouldBe("buyerEmail");
    }

    [Fact]
    public void A_buyer_email_of_255_characters_is_refused_and_254_is_accepted()
    {
        var (_, type, owner) = Arrange();
        var tooLong = new string('a', 255 - "@example.com".Length) + "@example.com";
        var longest = new string('a', 254 - "@example.com".Length) + "@example.com";

        Should.Throw<DomainValidationException>(() => Place(owner, [new OrderLineRequest(type.Id, 1)], buyerEmail: tooLong)).Field.ShouldBe("buyerEmail");
        Place(owner, [new OrderLineRequest(type.Id, 1)], buyerEmail: longest).BuyerEmail.Length.ShouldBe(254);
    }

    [Fact]
    public void A_ticket_type_of_another_event_is_refused_naming_its_line()
    {
        var owner = NewEvent();
        var mine = AddType(owner);
        var other = AddType(NewEvent());

        var error = Should.Throw<DomainValidationException>(() => Place(owner, [new OrderLineRequest(mine.Id, 1), new OrderLineRequest(other.Id, 1)]));

        error.Field.ShouldBe("lines[1].ticketTypeId");
        error.Message.ShouldBe("This ticket type is not part of the event.");
    }

    [Fact]
    public void A_ticket_type_whose_sales_have_not_started_is_not_on_sale()
    {
        var owner = NewEvent();
        var later = AddType(owner, "Late bird", salesStartsAt: Now.AddMinutes(1));

        var error = Should.Throw<DomainValidationException>(() => Place(owner, [new OrderLineRequest(later.Id, 1)]));

        error.Field.ShouldBe("lines[0].ticketTypeId");
        error.Message.ShouldBe("Late bird is not on sale.");
    }

    [Fact]
    public void A_ticket_type_whose_sales_ended_is_not_on_sale_and_the_sales_start_itself_is_on_sale()
    {
        var owner = NewEvent();
        var ended = AddType(owner, "Early bird", salesStartsAt: Now.AddDays(-2), salesEndsAt: Now);
        var starting = AddType(owner, "Now", salesStartsAt: Now);

        Should.Throw<DomainValidationException>(() => Place(owner, [new OrderLineRequest(ended.Id, 1)])).Message.ShouldBe("Early bird is not on sale.");
        Place(owner, [new OrderLineRequest(starting.Id, 1)]).Status.ShouldBe(OrderStatus.AwaitingPayment);
    }

    [Fact]
    public void An_ended_event_is_not_on_sale()
    {
        var owner = NewEvent();
        var type = AddType(owner);

        var error = Should.Throw<DomainValidationException>(() => Place(owner, [new OrderLineRequest(type.Id, 1)], now: owner.EndsAt));

        error.Field.ShouldBe("eventId");
        error.Message.ShouldBe("The event is not on sale.");
    }

    [Fact]
    public void Not_enough_tickets_lists_every_short_type_with_requested_and_available()
    {
        var owner = NewEvent();
        var general = AddType(owner, quantity: 10);
        var vip = AddType(owner, "VIP", quantity: 5);
        var plenty = AddType(owner, "Plenty", quantity: 100);
        var counts = new TicketCounts(new Dictionary<Guid, (int Sold, int Held)>
        {
            [general.Id] = (6, 2),
            [vip.Id] = (5, 0),
        });

        var error = Should.Throw<NotEnoughTicketsException>(() => Place(
            owner,
            [new OrderLineRequest(general.Id, 3), new OrderLineRequest(plenty.Id, 1), new OrderLineRequest(vip.Id, 1)],
            counts));

        error.Shortages.ShouldBe(
        [
            new TicketShortage(0, general.Id, "General admission", 3, 2),
            new TicketShortage(2, vip.Id, "VIP", 1, 0),
        ]);
        error.Field.ShouldBe("lines");
        NotEnoughTicketsException.ShortageMessage(error.Shortages[0]).ShouldBe("Only 2 tickets of General admission remain.");
        NotEnoughTicketsException.ShortageMessage(error.Shortages[1]).ShouldBe("No tickets of VIP remain.");
        NotEnoughTicketsException.ShortageMessage(error.Shortages[0] with { Available = 1 }).ShouldBe("Only 1 ticket of General admission remains.");
    }

    [Fact]
    public void Exactly_the_available_tickets_can_be_ordered()
    {
        var owner = NewEvent();
        var type = AddType(owner, quantity: 10);
        var counts = new TicketCounts(new Dictionary<Guid, (int Sold, int Held)> { [type.Id] = (4, 3) });

        Place(owner, [new OrderLineRequest(type.Id, 3)], counts).TicketCount.ShouldBe(3);
    }

    [Fact]
    public void Ticket_counts_clamp_availability_between_0_and_the_quantity()
    {
        var id = Guid.CreateVersion7();
        var counts = new TicketCounts(new Dictionary<Guid, (int Sold, int Held)> { [id] = (8, 5) });

        counts.AvailableOf(id, 10).ShouldBe(0);
        counts.SoldOrHeldOf(id).ShouldBe(13);
        counts.AvailableOf(Guid.CreateVersion7(), 10).ShouldBe(10);
        TicketCounts.None.SoldOf(id).ShouldBe(0);
    }

    [Fact]
    public void Email_rule_is_shared_with_the_api()
    {
        Order.IsValidEmail(" ada@example.com ").ShouldBeTrue();
        Order.IsValidEmail(null).ShouldBeFalse();
        Order.IsValidEmail("a b@example.com").ShouldBeFalse();
    }

    private static (Order? Order, Acme.Ticketing.Domain.TicketTypes.TicketType Type, Acme.Ticketing.Domain.Events.Event Owner) Arrange()
    {
        var owner = NewEvent();
        return (null, AddType(owner), owner);
    }
}
