using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Orders;
using Acme.Ticketing.Domain.Orders;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Acme.Ticketing.UnitTests.Application.Orders;

/// <summary>Resolution of unknown outcomes and due expiries, moved out of <c>OrderService</c> (research R71, T003).</summary>
public sealed class OrderSettlementTests : OrderServiceTestBase
{
    private readonly Order _order;

    public OrderSettlementTests()
    {
        var (owner, type) = NewEvent();
        _order = Order.Place(owner, [new OrderLineRequest(type.Id, 2)], "Ada", "ada@example.com", Attendee, "place-key", TicketCounts.None, Now, 15, 10, Codes.NewCode);
        Orders.GetDetailAsync(_order.Id, Attendee, Arg.Any<CancellationToken>()).Returns(_ => new OrderDetail(_order, "Spring Concert"));
        Orders.GetDetailAsync(_order.Id, null, Arg.Any<CancellationToken>()).Returns(_ => new OrderDetail(_order, "Spring Concert"));
        Orders.LockAsync(_order.Id, Attendee, Arg.Any<CancellationToken>()).Returns(true);
        Orders.LockAsync(_order.Id, null, Arg.Any<CancellationToken>()).Returns(true);
        Orders.GetForChangeAsync(_order.Id, Arg.Any<CancellationToken>()).Returns(_order);
    }

    [Fact]
    public async Task Resolving_a_late_confirmation_creates_and_sends_a_reversal_with_its_own_attempt_id()
    {
        var charge = _order.StartPayment("pay-1", Now, 10, 5);
        _order.MarkPaymentUnknown(charge.Id, Now);
        Clock.Advance(TimeSpan.FromMinutes(40));
        Gateway.GetChargeAsync(charge.ProviderKey, Arg.Any<CancellationToken>()).Returns(GatewayResult.Succeeded("ch_late"));
        Gateway.RefundAsync(default!, default).ReturnsForAnyArgs(GatewayResult.Succeeded("re_1"));

        await Settlement.ResolvePendingPaymentAsync(_order.Id, Attendee, Token);

        var reversal = _order.Payments.Single(p => p.IsReversal);
        reversal.Outcome.ShouldBe(PaymentOutcome.Succeeded);
        await Gateway.Received(1).RefundAsync(Arg.Is<RefundRequest>(r => r.ProviderKey == reversal.Id.ToString()), Arg.Any<CancellationToken>());
        _order.Status.ShouldBe(OrderStatus.Expired);
    }

    [Fact]
    public async Task An_unreachable_provider_leaves_an_unknown_attempt_as_it_is()
    {
        var charge = _order.StartPayment("pay-1", Now, 10, 5);
        _order.MarkPaymentUnknown(charge.Id, Now);
        Gateway.GetChargeAsync(default!, default).ThrowsAsyncForAnyArgs(new PaymentProviderUnavailableException());

        await Settlement.ResolvePendingPaymentAsync(_order.Id, Attendee, Token);

        charge.Outcome.ShouldBe(PaymentOutcome.Unknown);
        await UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task A_stale_pending_charge_is_resolved_and_a_younger_one_is_left_alone()
    {
        var young = _order.StartPayment("pay-1", Now, 10, 5);
        Gateway.GetChargeAsync(default!, default).ReturnsForAnyArgs(GatewayResult.Succeeded("ch_1"));

        await Settlement.ResolvePendingPaymentAsync(_order.Id, Attendee, Token);
        young.Outcome.ShouldBe(PaymentOutcome.Pending);
        await Gateway.DidNotReceiveWithAnyArgs().GetChargeAsync(default!, default);

        Clock.Advance(TimeSpan.FromSeconds(61));
        await Settlement.ResolvePendingPaymentAsync(_order.Id, Attendee, Token);

        young.Outcome.ShouldBe(PaymentOutcome.Succeeded);
        _order.Status.ShouldBe(OrderStatus.Paid);
    }

    [Fact]
    public async Task Resolution_covers_declined_not_found_and_reversal_lookups()
    {
        var declined = _order.StartPayment("pay-1", Now, 10, 5);
        _order.MarkPaymentUnknown(declined.Id, Now);
        Gateway.GetChargeAsync(default!, default).ReturnsForAnyArgs(GatewayResult.Declined("No."));
        await Settlement.ResolvePendingPaymentAsync(_order.Id, Attendee, Token);
        declined.Outcome.ShouldBe(PaymentOutcome.Declined);
        _order.DeclinedPaymentCount.ShouldBe(1);

        var missing = _order.StartPayment("pay-2", Now, 10, 5);
        _order.MarkPaymentUnknown(missing.Id, Now);
        Gateway.GetChargeAsync(default!, default).ReturnsForAnyArgs(GatewayResult.NotFound);
        await Settlement.ResolvePendingPaymentAsync(_order.Id, Attendee, Token);
        missing.Outcome.ShouldBe(PaymentOutcome.Failed);
        missing.DeclineReason.ShouldBe("no charge");
    }

    [Fact]
    public async Task A_reversal_whose_lookup_finds_nothing_is_restarted_and_resent_with_the_same_provider_key()
    {
        var charge = _order.StartPayment("pay-1", Now, 10, 5);
        Clock.Advance(TimeSpan.FromMinutes(40));
        var reversal = _order.ReverseLateCharge(charge.Id, "ch_late", Clock.GetUtcNow());
        _order.MarkRefundUnknown(reversal.Id, Clock.GetUtcNow());
        Gateway.GetRefundAsync(default!, default).ReturnsForAnyArgs(GatewayResult.NotFound);
        Gateway.RefundAsync(default!, default).ReturnsForAnyArgs(GatewayResult.Succeeded("re_1"));

        await Settlement.ResolvePendingPaymentAsync(_order.Id, Attendee, Token);

        await Gateway.Received(1).RefundAsync(Arg.Is<RefundRequest>(r => r.ProviderKey == reversal.Id.ToString()), Arg.Any<CancellationToken>());
        reversal.Outcome.ShouldBe(PaymentOutcome.Succeeded);
    }

    [Fact]
    public async Task A_change_is_reported_as_changed()
    {
        var charge = _order.StartPayment("pay-1", Now, 10, 5);
        _order.MarkPaymentUnknown(charge.Id, Now);
        Gateway.GetChargeAsync(default!, default).ReturnsForAnyArgs(GatewayResult.Succeeded("ch_1"));

        var result = await Settlement.ResolvePendingPaymentAsync(_order.Id, null, Token);

        result.ShouldBe(SettlementResult.Changed);
    }

    [Fact]
    public async Task Nothing_to_resolve_and_an_unknown_order_are_nothing_to_do()
    {
        (await Settlement.ResolvePendingPaymentAsync(_order.Id, null, Token)).ShouldBe(SettlementResult.NothingToDo);
        (await Settlement.ResolvePendingPaymentAsync(Guid.CreateVersion7(), null, Token)).ShouldBe(SettlementResult.NothingToDo);
    }

    [Fact]
    public async Task An_attempt_settled_before_the_lock_is_nothing_to_do()
    {
        var charge = _order.StartPayment("pay-1", Now, 10, 5);
        _order.MarkPaymentUnknown(charge.Id, Now);
        Gateway.GetChargeAsync(default!, default).ReturnsForAnyArgs(_ =>
        {
            _order.DeclinePayment(charge.Id, "No.", Now);
            return GatewayResult.Succeeded("ch_1");
        });

        var result = await Settlement.ResolvePendingPaymentAsync(_order.Id, null, Token);

        result.ShouldBe(SettlementResult.NothingToDo);
        _order.Status.ShouldBe(OrderStatus.AwaitingPayment);
    }

    [Fact]
    public async Task An_unreachable_provider_is_reported_as_provider_unreachable()
    {
        var charge = _order.StartPayment("pay-1", Now, 10, 5);
        _order.MarkPaymentUnknown(charge.Id, Now);
        Gateway.GetChargeAsync(default!, default).ThrowsAsyncForAnyArgs(new PaymentProviderUnavailableException());

        var result = await Settlement.ResolvePendingPaymentAsync(_order.Id, null, Token);

        result.ShouldBe(SettlementResult.ProviderUnreachable);
    }
}
