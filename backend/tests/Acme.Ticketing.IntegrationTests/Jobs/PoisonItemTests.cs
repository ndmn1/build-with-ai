using Acme.Ticketing.Application.Orders;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Acme.Ticketing.IntegrationTests.Jobs;

/// <summary>US3-2, FR-411, FR-412, research R72: one order that always fails never blocks the others (T043).</summary>
public sealed class PoisonItemTests : JobTestBase
{
    private static readonly HashSet<Guid> Poison = [];

    protected override void ConfigureTestServices(IServiceCollection services) =>
        services.AddScoped<IOrderSettlement>(sp => new PoisoningSettlement(ActivatorUtilities.CreateInstance<OrderSettlement>(sp)));

    public override async ValueTask InitializeAsync()
    {
        Poison.Clear();
        await base.InitializeAsync();
    }

    private async Task<(Guid Poisoned, List<Guid> Healthy)> ArrangeAsync(int healthy)
    {
        var (eventId, typeId) = await ArrangeEventAsync(quantity: 1000);
        var poisoned = await InsertAwaitingAsync(eventId, typeId, 60, quantity: 1);
        Poison.Add(poisoned);
        var others = new List<Guid>();
        for (var n = 0; n < healthy; n++)
        {
            others.Add(await InsertAwaitingAsync(eventId, typeId, 50 - n % 10, quantity: 1));
        }

        return (poisoned, others);
    }

    private Task<double> WaitSecondsAsync(Guid item) =>
        OrderTestHelpers.ScalarAsync<double>(ConnectionString, "SELECT extract(epoch FROM next_attempt_at - last_failed_at) FROM job_item_failures WHERE item_id = @id", item);

    [Fact]
    public async Task The_healthy_orders_are_processed_and_the_failure_is_logged_with_identifiers_only()
    {
        var (poisoned, healthy) = await ArrangeAsync(20);

        var result = await RunExpiryAsync();

        result.ShouldBe(new(21, 20, 0, 1, false));
        foreach (var order in healthy)
        {
            (await StatusOfAsync(order)).ShouldBe("expired");
        }

        (await StatusOfAsync(poisoned)).ShouldBe("awaiting_payment");
        var line = Factory.Logs.Events.Single(e => e.MessageTemplate.Text.Contains("failed", StringComparison.Ordinal) && e.MessageTemplate.Text.Contains("item", StringComparison.Ordinal));
        var text = line.RenderMessage();
        text.ShouldContain(poisoned.ToString());
        text.ShouldContain(TestData.OrganizerA.ToString());
        (await CountAsync($"SELECT count(*) FROM job_item_failures WHERE tenant_id = '{TestData.OrganizerA}' AND item_id = '{poisoned}'")).ShouldBe(1);
    }

    [Fact]
    public async Task Failures_in_a_row_double_the_wait_and_the_alert_fires_at_the_fifth()
    {
        var (poisoned, _) = await ArrangeAsync(0);
        var waits = new List<double>();

        for (var n = 1; n <= 5; n++)
        {
            (await RunExpiryAsync()).Failed.ShouldBe(1);
            waits.Add(await WaitSecondsAsync(poisoned));
            Clock.Advance(TimeSpan.FromSeconds(waits[^1] + 1));
        }

        waits.ShouldBe([60, 120, 240, 480, 960]);
        (await CountAsync("SELECT consecutive_failures FROM job_item_failures")).ShouldBe(5);
        var alerts = Factory.Logs.Events.Where(e => e.RenderMessage().StartsWith("ALERT job-item-failing", StringComparison.Ordinal)).ToList();
        alerts.Count.ShouldBe(1);
        alerts[0].RenderMessage().ShouldContain(poisoned.ToString());
    }

    [Fact]
    public async Task A_poison_item_in_backoff_never_hides_a_healthy_one_in_a_batch_of_one()
    {
        var (poisoned, healthy) = await ArrangeAsync(2);

        (await RunExpiryAsync(batchSize: 1)).Failed.ShouldBe(1);
        var second = await RunExpiryAsync(batchSize: 1);

        second.Changed.ShouldBe(1);
        (await StatusOfAsync(poisoned)).ShouldBe("awaiting_payment");
        (await StatusOfAsync(healthy[0])).ShouldBe("expired");
    }

    [Fact]
    public async Task A_success_after_failures_clears_the_record()
    {
        var (poisoned, _) = await ArrangeAsync(0);
        await RunExpiryAsync();
        Poison.Clear();
        Clock.Advance(TimeSpan.FromSeconds(61));

        (await RunExpiryAsync()).Changed.ShouldBe(1);

        (await StatusOfAsync(poisoned)).ShouldBe("expired");
        (await CountAsync("SELECT count(*) FROM job_item_failures")).ShouldBe(0);
    }

    private sealed class PoisoningSettlement(IOrderSettlement inner) : IOrderSettlement
    {
        public Task<SettlementResult> ResolvePendingPaymentAsync(Guid orderId, string? attendeeId, CancellationToken cancellationToken) =>
            inner.ResolvePendingPaymentAsync(orderId, attendeeId, cancellationToken);

        public Task<SettlementResult> ExpireAsync(Guid orderId, DateTimeOffset now, CancellationToken cancellationToken) =>
            Poison.Contains(orderId) ? throw new InvalidOperationException("poison") : inner.ExpireAsync(orderId, now, cancellationToken);

        public Task SendReversalAsync(Guid orderId, Guid reversalId, CancellationToken cancellationToken) =>
            inner.SendReversalAsync(orderId, reversalId, cancellationToken);
    }
}
