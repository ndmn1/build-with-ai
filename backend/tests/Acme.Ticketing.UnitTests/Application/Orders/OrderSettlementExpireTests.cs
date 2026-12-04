using Acme.Ticketing.Application.Orders;
using Acme.Ticketing.Domain.Orders;
using NSubstitute;

namespace Acme.Ticketing.UnitTests.Application.Orders;

/// <summary><c>ExpireAsync</c>: lock, re-check under the lock, save once (research R71, FR-405, T028).</summary>
public sealed class OrderSettlementExpireTests : OrderServiceTestBase
{
    private readonly Order _order;

    public OrderSettlementExpireTests()
    {
        var (owner, type) = NewEvent();
        _order = Order.Place(owner, [new OrderLineRequest(type.Id, 2)], "Ada", "ada@example.com", Attendee, "place-key", TicketCounts.None, Now, 15, 10, Codes.NewCode);
        Orders.LockAsync(_order.Id, null, Arg.Any<CancellationToken>()).Returns(true);
        Orders.GetForChangeAsync(_order.Id, Arg.Any<CancellationToken>()).Returns(_order);
    }

    [Fact]
    public async Task A_due_order_is_expired_saved_once_and_reported_as_changed()
    {
        Clock.Advance(TimeSpan.FromMinutes(16));

        var result = await Settlement.ExpireAsync(_order.Id, Clock.GetUtcNow(), Token);

        result.ShouldBe(SettlementResult.Changed);
        _order.Status.ShouldBe(OrderStatus.Expired);
        await UnitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task An_order_not_yet_due_returns_nothing_to_do_and_writes_nothing()
    {
        var result = await Settlement.ExpireAsync(_order.Id, Now.AddMinutes(14), Token);

        result.ShouldBe(SettlementResult.NothingToDo);
        _order.Status.ShouldBe(OrderStatus.AwaitingPayment);
        await UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task An_order_already_settled_by_a_request_returns_nothing_to_do()
    {
        var charge = _order.StartPayment("pay-1", Now, 10, 5);
        _order.CompletePayment(charge.Id, "ch_1", Now, Codes.NewCode);

        var result = await Settlement.ExpireAsync(_order.Id, Now.AddHours(1), Token);

        result.ShouldBe(SettlementResult.NothingToDo);
        _order.Status.ShouldBe(OrderStatus.Paid);
        await UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task An_order_with_a_charge_in_flight_is_not_expired_while_its_grace_period_runs()
    {
        var charge = _order.StartPayment("pay-1", Now, 10, 5);
        _order.MarkPaymentUnknown(charge.Id, Now.AddMinutes(14));

        var result = await Settlement.ExpireAsync(_order.Id, Now.AddMinutes(16), Token);

        result.ShouldBe(SettlementResult.NothingToDo);
        _order.Status.ShouldBe(OrderStatus.AwaitingPayment);
    }

    [Fact]
    public async Task An_unknown_order_is_nothing_to_do()
    {
        var result = await Settlement.ExpireAsync(Guid.CreateVersion7(), Now, Token);

        result.ShouldBe(SettlementResult.NothingToDo);
    }
}
