using Acme.Ticketing.Application.Events;
using Acme.Ticketing.Application.Orders;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Orders;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Acme.Ticketing.UnitTests.Application.Orders;

/// <summary>plan.md "Key design notes" place path, research R55, R57, R61 (T023).</summary>
public sealed class OrderServicePlaceTests : OrderServiceTestBase
{
    [Fact]
    public async Task Placing_locks_the_event_shared_then_the_ticket_types_in_id_order_then_counts_and_saves()
    {
        var (owner, general) = NewEvent();
        var vip = owner.AddTicketType("VIP", null, 80m, "EUR", 10, null, null, Now.AddDays(-1));
        ArrangePlace(owner);
        var ordered = new[] { general.Id, vip.Id }.Order().ToList();

        var response = await Service.PlaceAsync(Command(owner, (general.Id, 2), (vip.Id, 1)), Token);

        response.Status.ShouldBe("awaitingPayment");
        response.Total.ShouldBe(130.00m);
        Received.InOrder(() =>
        {
            Orders.FindByRequestKeyAsync(Attendee, "key-1", Arg.Any<DateTimeOffset>(), Token);
            Events.LockAsync(owner.Id, true, Arg.Any<CancellationToken>());
            TicketTypes.LockAsync(Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.SequenceEqual(ordered)), Arg.Any<CancellationToken>());
            Events.GetForChangeAsync(owner.Id, Arg.Any<CancellationToken>());
            Orders.GetTicketCountsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Now, Arg.Any<CancellationToken>());
            Orders.Add(Arg.Any<Order>());
            UnitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>());
        });
    }

    [Fact]
    public async Task An_order_already_placed_with_the_key_is_returned_without_locks()
    {
        var (owner, type) = NewEvent();
        ArrangePlace(owner);
        var existing = Order.Place(
            owner,
            [new OrderLineRequest(type.Id, 1)],
            "Ada",
            "ada@example.com",
            Attendee,
            "key-1",
            TicketCounts.None,
            Now,
            15,
            10,
            () => "CODE0000000000000000000001");
        Orders.FindByRequestKeyAsync(default!, default!, default, default).ReturnsForAnyArgs(existing.Id);
        Orders.GetDetailAsync(existing.Id, Attendee, Arg.Any<CancellationToken>()).Returns(new OrderDetail(existing, "Spring Concert"));

        var response = await Service.PlaceAsync(Command(owner, (type.Id, 1)), Token);

        response.Id.ShouldBe(existing.Id);
        await Events.DidNotReceiveWithAnyArgs().LockAsync(default, default, default);
        Orders.DidNotReceiveWithAnyArgs().Add(default!);
    }

    [Fact]
    public async Task The_key_lookup_only_covers_the_retention_window()
    {
        var (owner, type) = NewEvent();
        ArrangePlace(owner);

        await Service.PlaceAsync(Command(owner, (type.Id, 1)), Token);

        await Orders.Received(1).FindByRequestKeyAsync(Attendee, "key-1", Now.AddHours(-24), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task An_event_that_cannot_be_locked_is_not_on_sale()
    {
        var (owner, type) = NewEvent();
        ArrangePlace(owner);
        Events.LockAsync(owner.Id, true, Token).Returns((EventLock?)null);

        var error = await Should.ThrowAsync<DomainValidationException>(() => Service.PlaceAsync(Command(owner, (type.Id, 1)), Token));

        error.Field.ShouldBe("eventId");
        error.Message.ShouldBe("The event is not on sale.");
        Orders.DidNotReceiveWithAnyArgs().Add(default!);
    }

    [Fact]
    public async Task Not_enough_tickets_changes_nothing()
    {
        var (owner, type) = NewEvent(quantity: 5);
        ArrangePlace(owner, new TicketCounts(new Dictionary<Guid, (int Sold, int Held)> { [type.Id] = (4, 0) }));

        await Should.ThrowAsync<NotEnoughTicketsException>(() => Service.PlaceAsync(Command(owner, (type.Id, 2)), Token));

        Orders.DidNotReceiveWithAnyArgs().Add(default!);
        await UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task A_ticket_code_collision_is_retried_once()
    {
        var (owner, type) = NewEvent();
        ArrangePlace(owner);
        UnitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>()).Returns(
            _ => Task.FromException<int>(new TicketCodeCollisionException()),
            _ => Task.FromResult(1));

        var response = await Service.PlaceAsync(Command(owner, (type.Id, 1)), Token);

        response.Status.ShouldBe("awaitingPayment");
        UnitOfWork.Received(1).DiscardChanges();
        await UnitOfWork.Received(2).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_second_ticket_code_collision_is_not_swallowed()
    {
        var (owner, type) = NewEvent();
        ArrangePlace(owner);
        UnitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new TicketCodeCollisionException());

        await Should.ThrowAsync<TicketCodeCollisionException>(() => Service.PlaceAsync(Command(owner, (type.Id, 1)), Token));
    }
}
