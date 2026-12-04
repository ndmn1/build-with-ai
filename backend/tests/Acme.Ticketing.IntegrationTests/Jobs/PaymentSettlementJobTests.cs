using Acme.Ticketing.IntegrationTests.Infrastructure;
using static Acme.Ticketing.IntegrationTests.Infrastructure.OrderTestHelpers;

namespace Acme.Ticketing.IntegrationTests.Jobs;

/// <summary>US1-2 to US1-4, FR-402, FR-403, FR-404: unknown payment outcomes are settled with the provider by the job (T030).</summary>
public sealed class PaymentSettlementJobTests : JobTestBase
{
    private async Task<(Guid Order, Guid Payment)> ArrangeUnknownChargeAsync(int placedMinutesAgo = 5)
    {
        var (eventId, typeId) = await ArrangeEventAsync();
        var paymentId = Guid.CreateVersion7();
        var order = await InsertAwaitingAsync(
            eventId,
            typeId,
            placedMinutesAgo,
            payments: [new PaymentSpec(Outcome: "unknown", RequestKey: paymentId.ToString(), AttemptedAt: Clock.GetUtcNow().AddMinutes(-3), Id: paymentId)]);
        return (order, paymentId);
    }

    [Fact]
    public async Task A_charge_that_succeeded_at_the_provider_makes_the_order_paid_with_tickets()
    {
        var (order, payment) = await ArrangeUnknownChargeAsync();
        (await ChargeAtProviderAsync(payment, order)).Outcome.ShouldBe(Acme.Ticketing.Application.Abstractions.GatewayOutcome.Succeeded);

        var result = await RunSettlementAsync();

        result.ShouldBe(new(1, 1, 0, 0, false));
        (await StatusOfAsync(order)).ShouldBe("paid");
        (await CountAsync("SELECT count(*) FROM tickets WHERE order_id = @id", order)).ShouldBe(2);
        (await ScalarAsync<string>(ConnectionString, "SELECT outcome FROM payments WHERE id = @id", payment)).ShouldBe("succeeded");
        (await AuditActionsAsync(order)).ShouldContain("order.paid");
    }

    [Fact]
    public async Task A_charge_the_provider_never_saw_is_rejected_and_the_order_stays_open_for_a_new_attempt()
    {
        var (order, payment) = await ArrangeUnknownChargeAsync();

        var result = await RunSettlementAsync();

        result.Changed.ShouldBe(1);
        (await StatusOfAsync(order)).ShouldBe("awaiting_payment");
        (await ScalarAsync<string>(ConnectionString, "SELECT outcome FROM payments WHERE id = @id", payment)).ShouldBe("failed");
        (await AuditActionsAsync(order)).ShouldNotContain("order.paid");
    }

    [Fact]
    public async Task A_charge_confirmed_after_the_order_expired_is_reversed_at_the_provider()
    {
        var (order, payment) = await ArrangeUnknownChargeAsync(placedMinutesAgo: 30);
        await ChargeAtProviderAsync(payment, order);

        var result = await RunSettlementAsync();

        result.Changed.ShouldBe(1);
        (await StatusOfAsync(order)).ShouldBe("expired");
        (await AuditActionsAsync(order)).ShouldContain("order.charge-reversed");
        Provider.RefundCalls.ShouldBe(1);
        (await CountAsync("SELECT count(*) FROM payments WHERE order_id = @id AND kind = 'refund' AND charge_payment_id IS NOT NULL AND outcome = 'succeeded'", order)).ShouldBe(1);
    }

    [Fact]
    public async Task An_unreachable_provider_changes_nothing_counts_a_skip_and_the_next_run_settles_it()
    {
        var (order, payment) = await ArrangeUnknownChargeAsync();
        await ChargeAtProviderAsync(payment, order);
        Provider.LookupsUnavailable = true;

        var down = await RunSettlementAsync();

        down.ShouldBe(new(1, 0, 1, 0, false));
        (await StatusOfAsync(order)).ShouldBe("awaiting_payment");
        (await CountAsync("SELECT count(*) FROM job_item_failures")).ShouldBe(0);

        Provider.LookupsUnavailable = false;
        (await RunSettlementAsync()).Changed.ShouldBe(1);
        (await StatusOfAsync(order)).ShouldBe("paid");
    }

    [Fact]
    public async Task A_second_run_changes_nothing_and_leaves_one_set_of_tickets_and_audit_records()
    {
        var (order, payment) = await ArrangeUnknownChargeAsync();
        await ChargeAtProviderAsync(payment, order);
        await RunSettlementAsync();

        var second = await RunSettlementAsync();

        second.ShouldBe(new(0, 0, 0, 0, false));
        (await CountAsync("SELECT count(*) FROM tickets WHERE order_id = @id", order)).ShouldBe(2);
        (await AuditActionsAsync(order)).Count(a => a == "order.paid").ShouldBe(1);
    }

    [Fact]
    public async Task A_pending_attempt_younger_than_the_stale_age_is_left_alone()
    {
        var (eventId, typeId) = await ArrangeEventAsync();
        var order = await InsertAwaitingAsync(eventId, typeId, 5, payments: [new PaymentSpec(Outcome: "pending", AttemptedAt: Clock.GetUtcNow().AddSeconds(-20))]);

        (await RunSettlementAsync()).Found.ShouldBe(0);
        (await StatusOfAsync(order)).ShouldBe("awaiting_payment");
    }

    [Fact]
    public async Task An_unknown_refund_that_succeeded_at_the_provider_completes_the_refund()
    {
        var (eventId, typeId) = await ArrangeEventAsync();
        var refundId = Guid.CreateVersion7();
        var order = await InsertPaidAsync(eventId, typeId, [new PaymentSpec("refund", "unknown", refundId.ToString(), Clock.GetUtcNow().AddMinutes(-2), Id: refundId)]);
        var charge = await ScalarAsync<Guid>(ConnectionString, "SELECT id FROM payments WHERE order_id = @id AND kind = 'charge'", order);
        await Provider.RefundAsync(
            new Acme.Ticketing.Application.Abstractions.RefundRequest(refundId.ToString(), "ch_1", 5000, "EUR", order),
            CancellationToken.None);
        charge.ShouldNotBe(Guid.Empty);

        var result = await RunSettlementAsync();

        result.Changed.ShouldBe(1);
        (await ScalarAsync<string>(ConnectionString, "SELECT outcome FROM payments WHERE id = @id", refundId)).ShouldBe("succeeded");
    }
}
