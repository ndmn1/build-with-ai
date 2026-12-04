using Acme.Ticketing.Application.Jobs;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using static Acme.Ticketing.IntegrationTests.Infrastructure.OrderTestHelpers;

namespace Acme.Ticketing.IntegrationTests.Jobs;

/// <summary>Discovery: which orders each job finds and in which order, <c>contracts/order-settlement.md</c> (T010).</summary>
public sealed class JobWorkSourceTests : JobTestBase
{
    private Task<IReadOnlyList<JobItem>> ExpirableAsync(int batch = 200) =>
        WithScopeAsync<IJobWorkSource, IReadOnlyList<JobItem>>(s => s.FindExpirableOrdersAsync(Clock.GetUtcNow(), Clock.GetUtcNow() - Skew, batch, CancellationToken.None));

    private Task<IReadOnlyList<JobItem>> ToSettleAsync(int batch = 200) =>
        WithScopeAsync<IJobWorkSource, IReadOnlyList<JobItem>>(s => s.FindOrdersToSettleAsync(Clock.GetUtcNow(), 60, batch, CancellationToken.None));

    [Fact]
    public async Task Expiry_finds_only_awaiting_orders_past_the_hold_with_no_charge_in_flight()
    {
        var (eventId, typeId) = await ArrangeEventAsync();
        var due = await InsertAwaitingAsync(eventId, typeId, placedMinutesAgo: 20);
        await InsertAwaitingAsync(eventId, typeId, placedMinutesAgo: 10);
        await InsertAwaitingAsync(eventId, typeId, placedMinutesAgo: 16, payments: [new PaymentSpec(Outcome: "unknown", AttemptedAt: Clock.GetUtcNow().AddMinutes(-16))]);
        await InsertAwaitingAsync(eventId, typeId, placedMinutesAgo: 16, payments: [new PaymentSpec(Outcome: "pending", AttemptedAt: Clock.GetUtcNow().AddMinutes(-16))]);
        await InsertAwaitingAsync(eventId, typeId, placedMinutesAgo: 16, graceEndsAt: Clock.GetUtcNow().AddMinutes(5));
        var declined = await InsertAwaitingAsync(eventId, typeId, placedMinutesAgo: 30, payments: [new PaymentSpec(Outcome: "declined", RequestKey: "k1", AttemptedAt: Clock.GetUtcNow().AddMinutes(-20))]);
        var deleted = await InsertAwaitingAsync(eventId, typeId, placedMinutesAgo: 40);
        await ExecuteAsync(ConnectionString, "UPDATE orders SET is_deleted = true WHERE id = @id", deleted);
        await InsertPaidAsync(eventId, typeId);

        var found = await ExpirableAsync();

        found.Select(i => i.ItemId).ShouldBe([declined, due], ignoreOrder: true);
        found.ShouldAllBe(i => i.TenantId == TestData.OrganizerA);
    }

    [Fact]
    public async Task Expiry_leaves_out_an_order_one_second_inside_the_skew_tolerance()
    {
        var (eventId, typeId) = await ArrangeEventAsync();
        await InsertOrderAsync(
            ConnectionString,
            TestData.OrganizerA,
            eventId,
            "attendee-1",
            "awaiting_payment",
            [new LineSpec(typeId, 1)],
            holdExpiresAt: Clock.GetUtcNow().AddSeconds(-4),
            placedAt: Clock.GetUtcNow().AddMinutes(-15));

        (await ExpirableAsync()).ShouldBeEmpty();
        Clock.Advance(TimeSpan.FromSeconds(2));
        (await ExpirableAsync()).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Settlement_finds_unknown_and_stale_pending_attempts_in_any_order_status_and_nothing_else()
    {
        var (eventId, typeId) = await ArrangeEventAsync();
        var awaitingUnknown = await InsertAwaitingAsync(eventId, typeId, 5, payments: [new PaymentSpec(Outcome: "unknown", AttemptedAt: Clock.GetUtcNow().AddMinutes(-3))]);
        var stalePending = await InsertAwaitingAsync(eventId, typeId, 5, payments: [new PaymentSpec(Outcome: "pending", AttemptedAt: Clock.GetUtcNow().AddSeconds(-61))]);
        await InsertAwaitingAsync(eventId, typeId, 5, payments: [new PaymentSpec(Outcome: "pending", AttemptedAt: Clock.GetUtcNow().AddSeconds(-30))]);
        var paidRefund = await InsertPaidAsync(eventId, typeId, [new PaymentSpec("refund", "unknown", "refund-1", Clock.GetUtcNow().AddMinutes(-2))]);
        var expiredLate = await InsertOrderAsync(
            ConnectionString,
            TestData.OrganizerA,
            eventId,
            "attendee-1",
            "expired",
            [new LineSpec(typeId, 1)],
            holdExpiresAt: Clock.GetUtcNow().AddMinutes(-20),
            payments: [new PaymentSpec(Outcome: "unknown", AttemptedAt: Clock.GetUtcNow().AddMinutes(-19))],
            placedAt: Clock.GetUtcNow().AddMinutes(-35));
        await InsertPaidAsync(eventId, typeId);
        await InsertAwaitingAsync(eventId, typeId, 5, payments: [new PaymentSpec(Outcome: "declined", RequestKey: "k", AttemptedAt: Clock.GetUtcNow().AddMinutes(-4))]);
        var deleted = await InsertAwaitingAsync(eventId, typeId, 5, payments: [new PaymentSpec(Outcome: "unknown", AttemptedAt: Clock.GetUtcNow().AddMinutes(-3))]);
        await ExecuteAsync(ConnectionString, "UPDATE orders SET is_deleted = true WHERE id = @id", deleted);

        var found = await ToSettleAsync();

        found.Select(i => i.ItemId).ShouldBe([expiredLate, awaitingUnknown, paidRefund, stalePending], ignoreOrder: true);
    }

    [Fact]
    public async Task Items_in_backoff_are_left_out_and_come_back_behind_healthy_ones_when_the_backoff_ends()
    {
        var (eventId, typeId) = await ArrangeEventAsync();
        var oldest = await InsertAwaitingAsync(eventId, typeId, placedMinutesAgo: 60);
        var middle = await InsertAwaitingAsync(eventId, typeId, placedMinutesAgo: 40);
        var newest = await InsertAwaitingAsync(eventId, typeId, placedMinutesAgo: 20);
        await WithScopeAsync<IJobItemFailureStore, int>(s => s.RecordFailureAsync(JobsOptions.OrderExpiryName, TestData.OrganizerA, oldest, "X", CancellationToken.None));

        (await ExpirableAsync()).Select(i => i.ItemId).ShouldBe([middle, newest]);

        Clock.Advance(TimeSpan.FromSeconds(61));
        (await ExpirableAsync()).Select(i => i.ItemId).ShouldBe([middle, newest, oldest]);
    }

    [Fact]
    public async Task The_order_is_oldest_first_with_the_id_as_tie_break_and_the_batch_size_caps_the_list()
    {
        var (eventId, typeId) = await ArrangeEventAsync();
        var first = await InsertAwaitingAsync(eventId, typeId, placedMinutesAgo: 50);
        var second = await InsertAwaitingAsync(eventId, typeId, placedMinutesAgo: 40);
        var third = await InsertAwaitingAsync(eventId, typeId, placedMinutesAgo: 30);

        (await ExpirableAsync()).Select(i => i.ItemId).ShouldBe([first, second, third]);
        (await ExpirableAsync(2)).Select(i => i.ItemId).ShouldBe([first, second]);
    }

    [Fact]
    public async Task Orders_of_two_organizers_are_both_found_with_their_own_tenant()
    {
        var (eventA, typeA) = await ArrangeEventAsync(TestData.OrganizerA);
        var (eventB, typeB) = await ArrangeEventAsync(TestData.OrganizerB);
        var a = await InsertAwaitingAsync(eventA, typeA, 30, TestData.OrganizerA);
        var b = await InsertAwaitingAsync(eventB, typeB, 25, TestData.OrganizerB);

        var found = await ExpirableAsync();

        found.ShouldBe([new JobItem(TestData.OrganizerA, a), new JobItem(TestData.OrganizerB, b)]);
    }

    [Fact]
    public async Task A_failure_record_of_another_job_does_not_hide_the_item()
    {
        var (eventId, typeId) = await ArrangeEventAsync();
        var order = await InsertAwaitingAsync(eventId, typeId, placedMinutesAgo: 30);
        await WithScopeAsync<IJobItemFailureStore, int>(s => s.RecordFailureAsync(JobsOptions.PaymentSettlementName, TestData.OrganizerA, order, "X", CancellationToken.None));

        (await ExpirableAsync()).Select(i => i.ItemId).ShouldBe([order]);
    }
}
