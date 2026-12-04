using Acme.Ticketing.IntegrationTests.Infrastructure;
using static Acme.Ticketing.IntegrationTests.Infrastructure.OrderTestHelpers;

namespace Acme.Ticketing.IntegrationTests.Jobs;

/// <summary>FR-404, SC-402: a job and a request settle one order to the same end state, once (T031).</summary>
public sealed class SettlementParityTests : JobTestBase
{
    private async Task<(Guid Order, Guid Payment)> ArrangeAsync()
    {
        var (eventId, typeId) = await ArrangeEventAsync();
        var paymentId = Guid.CreateVersion7();
        var order = await InsertAwaitingAsync(
            eventId,
            typeId,
            5,
            payments: [new PaymentSpec(Outcome: "unknown", RequestKey: paymentId.ToString(), AttemptedAt: Clock.GetUtcNow().AddMinutes(-3), Id: paymentId)]);
        await ChargeAtProviderAsync(paymentId, order);
        return (order, paymentId);
    }

    private async Task<(string Status, long Tickets, long Paid, long Payments)> StateAsync(Guid order) =>
        (await StatusOfAsync(order),
         await CountAsync("SELECT count(*) FROM tickets WHERE order_id = @id", order),
         (await AuditActionsAsync(order)).Count(a => a == "order.paid"),
         await CountAsync("SELECT count(*) FROM payments WHERE order_id = @id", order));

    [Fact]
    public async Task The_job_and_a_read_of_the_order_reach_the_same_end_state()
    {
        var (viaJob, _) = await ArrangeAsync();
        var (viaRead, _) = await ArrangeAsync();
        await RunSettlementAsync(batchSize: 1);
        using var attendee = Factory.CreateClient(TestTokens.Attendee(1, TestData.OrganizerA));
        (await attendee.GetAsync($"/api/v1/me/orders/{viaRead}", TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
        await RunSettlementAsync();

        var job = await StateAsync(viaJob);
        var read = await StateAsync(viaRead);

        job.ShouldBe(read);
        job.Status.ShouldBe("paid");
        job.Tickets.ShouldBe(2);
        job.Paid.ShouldBe(1);
    }

    [Fact]
    public async Task A_request_and_the_job_settling_one_order_at_once_apply_it_once()
    {
        for (var round = 0; round < 5; round++)
        {
            var (order, _) = await ArrangeAsync();
            using var attendee = Factory.CreateClient(TestTokens.Attendee(1, TestData.OrganizerA));

            await Task.WhenAll(
                Task.Run(async () => (await attendee.GetAsync($"/api/v1/me/orders/{order}", TestContext.Current.CancellationToken)).EnsureSuccessStatusCode()),
                Task.Run(() => RunSettlementAsync()));

            var state = await StateAsync(order);
            state.Status.ShouldBe("paid", $"round {round}");
            state.Tickets.ShouldBe(2, $"round {round}");
            state.Paid.ShouldBe(1, $"round {round}");
            state.Payments.ShouldBe(1, $"round {round}");
        }
    }
}
