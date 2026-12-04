using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Orders;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Orders;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Acme.Ticketing.UnitTests.Application.Orders;

/// <summary>Research R60: the refund in three steps, with resolution and same-key retries (T091).</summary>
public sealed class OrderAdminServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken Token = new CancellationTokenSource().Token;

    private readonly IOrderRepository _orders = Substitute.For<IOrderRepository>();
    private readonly IOrderSettlement _orderService = Substitute.For<IOrderSettlement>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly IPaymentGateway _gateway = Substitute.For<IPaymentGateway>();
    private readonly IApplicationStopping _stopping = Substitute.For<IApplicationStopping>();
    private readonly FakeTimeProvider _clock = new(Now);
    private readonly OrderAdminService _service;
    private readonly Order _order;
    private int _codes;

    public OrderAdminServiceTests()
    {
        _stopping.Token.Returns(new CancellationTokenSource().Token);
        var owner = Acme.Ticketing.Domain.Events.Event.Create("Spring Concert", null, Now.AddDays(10), Now.AddDays(10).AddHours(3), null, Now.AddDays(-1));
        var type = owner.AddTicketType("General admission", null, 25m, "EUR", 100, null, null, Now.AddDays(-1));
        _order = Order.Place(owner, [new OrderLineRequest(type.Id, 2)], "Ada", "ada@example.com", "attendee-1", "k", TicketCounts.None, Now, 15, 10, () => $"CODE{++_codes:D22}");
        var charge = _order.StartPayment("pay", Now, 10, 5);
        _order.CompletePayment(charge.Id, "ch_1", Now, () => $"CODE{++_codes:D22}");
        _orders.GetDetailAsync(_order.Id, null, Arg.Any<CancellationToken>()).Returns(_ => new OrderDetail(_order, "Spring Concert"));
        _orders.LockAsync(_order.Id, null, Arg.Any<CancellationToken>()).Returns(true);
        _orders.GetForChangeAsync(_order.Id, Arg.Any<CancellationToken>()).Returns(_order);
        _service = new OrderAdminService(_orders, _orderService, new PassThroughUnitOfWork(_unitOfWork), _gateway, _stopping, _clock);
    }

    [Fact]
    public async Task Refund_resolves_first_starts_the_attempt_calls_the_provider_with_its_id_and_the_charge_reference_then_completes()
    {
        RefundRequest? sent = null;
        _gateway.RefundAsync(Arg.Do<RefundRequest>(r => sent = r), Arg.Any<CancellationToken>()).Returns(GatewayResult.Succeeded("re_1"));

        var response = await _service.RefundAsync(_order.Id, "refund-1", Token);

        response.Status.ShouldBe("refunded");
        var refund = _order.Payments.Single(p => p.Kind == PaymentKind.Refund);
        sent.ShouldNotBeNull();
        sent.ProviderKey.ShouldBe(refund.Id.ToString());
        sent.ChargeReference.ShouldBe("ch_1");
        sent.AmountMinorUnits.ShouldBe(5000);
        Received.InOrder(() =>
        {
            _orderService.ResolvePendingPaymentAsync(_order.Id, null, Arg.Any<CancellationToken>());
            _gateway.RefundAsync(Arg.Any<RefundRequest>(), Arg.Any<CancellationToken>());
        });
    }

    [Fact]
    public async Task A_zero_total_order_never_calls_the_provider()
    {
        var owner = Acme.Ticketing.Domain.Events.Event.Create("Free", null, Now.AddDays(10), Now.AddDays(10).AddHours(3), null, Now.AddDays(-1));
        var free = Order.Place(
            owner,
            [new OrderLineRequest(owner.AddTicketType("Free", null, 0m, "EUR", 10, null, null, Now.AddDays(-1)).Id, 1)],
            "Ada",
            "ada@example.com",
            "attendee-1",
            "k2",
            TicketCounts.None,
            Now,
            15,
            10,
            () => $"CODE{++_codes:D22}");
        _orders.GetDetailAsync(free.Id, null, Arg.Any<CancellationToken>()).Returns(_ => new OrderDetail(free, "Free"));
        _orders.LockAsync(free.Id, null, Arg.Any<CancellationToken>()).Returns(true);
        _orders.GetForChangeAsync(free.Id, Arg.Any<CancellationToken>()).Returns(free);

        var response = await _service.RefundAsync(free.Id, "refund-1", Token);

        response.Status.ShouldBe("refunded");
        await _gateway.DidNotReceiveWithAnyArgs().RefundAsync(default!, default);
    }

    [Fact]
    public async Task A_decline_leaves_the_order_paid_and_throws_refund_declined_and_the_same_key_then_adds_a_new_attempt()
    {
        _gateway.RefundAsync(default!, default).ReturnsForAnyArgs(GatewayResult.Declined("Window closed."));

        var error = await Should.ThrowAsync<RefundDeclinedException>(() => _service.RefundAsync(_order.Id, "refund-1", Token));

        error.DeclineReason.ShouldBe("Window closed.");
        _order.Status.ShouldBe(OrderStatus.Paid);
        _gateway.ReturnsForAll(GatewayResult.Succeeded("re_2"));

        await _service.RefundAsync(_order.Id, "refund-1", Token);

        var refunds = _order.Payments.Where(p => p.Kind == PaymentKind.Refund).ToList();
        refunds.Count.ShouldBe(2);
        refunds[0].ProviderKey.ShouldNotBe(refunds[1].ProviderKey);
        _order.Status.ShouldBe(OrderStatus.Refunded);
    }

    [Fact]
    public async Task An_unavailable_provider_marks_the_refund_unknown_and_the_same_key_after_a_lookup_finding_nothing_resends_with_the_same_key()
    {
        _gateway.RefundAsync(default!, default).ThrowsAsyncForAnyArgs(new PaymentProviderUnavailableException());

        await Should.ThrowAsync<PaymentUnavailableException>(() => _service.RefundAsync(_order.Id, "refund-1", Token));

        var attempt = _order.Payments.Single(p => p.Kind == PaymentKind.Refund);
        attempt.Outcome.ShouldBe(PaymentOutcome.Unknown);
        _orderService.ResolvePendingPaymentAsync(default, default, default).ReturnsForAnyArgs(_ =>
        {
            _order.MarkRefundNotFound(attempt.Id, Now);
            return Task.FromResult(SettlementResult.Changed);
        });
        var keys = new List<string>();
        _gateway.RefundAsync(Arg.Do<RefundRequest>(r => keys.Add(r.ProviderKey)), Arg.Any<CancellationToken>()).Returns(GatewayResult.Succeeded("re_1"));

        await _service.RefundAsync(_order.Id, "refund-1", Token);

        keys.ShouldBe([attempt.ProviderKey]);
        _order.Payments.Count(p => p.Kind == PaymentKind.Refund).ShouldBe(1);
        _order.Status.ShouldBe(OrderStatus.Refunded);
    }

    [Fact]
    public async Task A_refund_of_an_unknown_order_is_not_found_and_a_repeated_succeeded_key_returns_the_order()
    {
        await Should.ThrowAsync<NotFoundException>(() => _service.RefundAsync(Guid.CreateVersion7(), "k", Token));
        _gateway.RefundAsync(default!, default).ReturnsForAnyArgs(GatewayResult.Succeeded("re_1"));
        await _service.RefundAsync(_order.Id, "refund-1", Token);

        var again = await _service.RefundAsync(_order.Id, "refund-1", Token);

        again.Status.ShouldBe("refunded");
        await _gateway.Received(1).RefundAsync(Arg.Any<RefundRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Get_resolves_first_and_list_maps_the_summaries_with_the_buyer()
    {
        var summary = new OrderSummary(_order.Id, Guid.CreateVersion7(), "Spring Concert", OrderStatus.Paid, null, null, "EUR", 50m, 2, Now, "Ada", "ada@example.com");
        _orders.SearchAsync(Arg.Any<ListOrdersQuery>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>()).Returns(([summary], 1));

        var order = await _service.GetAsync(_order.Id, Token);
        var page = await _service.ListAsync(new ListOrdersQuery(1, 20), Token);

        await _orderService.Received(1).ResolvePendingPaymentAsync(_order.Id, null, Token);
        order.AttendeeId.ShouldBe("attendee-1");
        order.Payments.Single().Kind.ShouldBe("charge");
        page.Items.Single().BuyerEmail.ShouldBe("ada@example.com");
    }
}

internal static class GatewayExtensions
{
    public static void ReturnsForAll(this IPaymentGateway gateway, GatewayResult result) =>
        gateway.RefundAsync(default!, default).ReturnsForAnyArgs(result);
}
