using Acme.Ticketing.IntegrationTests.Infrastructure;
using static Acme.Ticketing.IntegrationTests.Infrastructure.OrderTestHelpers;

namespace Acme.Ticketing.IntegrationTests.Jobs;

/// <summary>US1-1, FR-401, FR-406, FR-407, SC-401: unpaid orders past their hold are recorded as expired by the job (T029).</summary>
public sealed class OrderExpiryJobTests : JobTestBase
{
    [Fact]
    public async Task Us1_1_an_unpaid_order_past_its_hold_becomes_expired_with_a_system_audit_record_and_nothing_else_changes()
    {
        var (eventId, typeId) = await ArrangeEventAsync();
        var order = await InsertAwaitingAsync(eventId, typeId, placedMinutesAgo: 20, quantity: 3);
        var before = await ReadTicketCountsAsync(ConnectionString, typeId, Clock.GetUtcNow());
        var payments = await CountAsync("SELECT count(*) FROM payments");
        var tickets = await CountAsync("SELECT count(*) FROM tickets");

        var result = await RunExpiryAsync();

        result.ShouldBe(new(1, 1, 0, 0, false));
        (await StatusOfAsync(order)).ShouldBe("expired");
        var record = (await TestData.ReadAuditRecordsAsync(ConnectionString, order)).Single(a => a.Action == "order.expired");
        record.ActorId.ShouldBe("system");
        record.TenantId.ShouldBe(TestData.OrganizerA);
        record.Outcome.ShouldBe("Succeeded");
        var change = record.Changes.Single(c => c.Field == "status");
        change.OldValue.ShouldBe("awaitingPayment");
        change.NewValue.ShouldBe("expired");
        (await ReadTicketCountsAsync(ConnectionString, typeId, Clock.GetUtcNow())).ShouldBe(before);
        (await CountAsync("SELECT count(*) FROM payments")).ShouldBe(payments);
        (await CountAsync("SELECT count(*) FROM tickets")).ShouldBe(tickets);
    }

    [Fact]
    public async Task Listings_and_availability_read_the_same_before_and_after_the_job()
    {
        var (eventId, typeId) = await ArrangeEventAsync(quantity: 10);
        var order = await InsertAwaitingAsync(eventId, typeId, placedMinutesAgo: 20, quantity: 4);
        using var admin = Factory.CreateClient(TestTokens.DefaultAdmin());
        var readBefore = await admin.GetStringAsync($"/api/v1/events/{eventId}/ticket-types/{typeId}", TestContext.Current.CancellationToken);
        var listBefore = await admin.GetStringAsync("/api/v1/orders", TestContext.Current.CancellationToken);

        await RunExpiryAsync();

        (await StatusOfAsync(order)).ShouldBe("expired");
        (await admin.GetStringAsync($"/api/v1/events/{eventId}/ticket-types/{typeId}", TestContext.Current.CancellationToken)).ShouldBe(readBefore);
        (await admin.GetStringAsync("/api/v1/orders", TestContext.Current.CancellationToken)).ShouldBe(listBefore);
    }

    [Fact]
    public async Task An_order_one_second_before_the_hold_end_plus_skew_is_not_touched()
    {
        var (eventId, typeId) = await ArrangeEventAsync();
        var order = await InsertOrderAsync(
            ConnectionString,
            TestData.OrganizerA,
            eventId,
            "attendee-1",
            "awaiting_payment",
            [new LineSpec(typeId, 1)],
            holdExpiresAt: Clock.GetUtcNow().AddSeconds(-4),
            placedAt: Clock.GetUtcNow().AddMinutes(-15));

        (await RunExpiryAsync()).Found.ShouldBe(0);
        (await StatusOfAsync(order)).ShouldBe("awaiting_payment");

        Clock.Advance(TimeSpan.FromSeconds(2));
        (await RunExpiryAsync()).Changed.ShouldBe(1);
        (await StatusOfAsync(order)).ShouldBe("expired");
    }

    [Theory]
    [InlineData("pending")]
    [InlineData("unknown")]
    public async Task An_order_with_a_charge_in_flight_is_not_expired_by_this_job(string outcome)
    {
        var (eventId, typeId) = await ArrangeEventAsync();
        var order = await InsertAwaitingAsync(eventId, typeId, 20, payments: [new PaymentSpec(Outcome: outcome, AttemptedAt: Clock.GetUtcNow().AddMinutes(-18))]);

        var result = await RunExpiryAsync();

        result.Found.ShouldBe(0);
        (await StatusOfAsync(order)).ShouldBe("awaiting_payment");
        (await AuditActionsAsync(order)).ShouldNotContain("order.expired");
    }

    [Fact]
    public async Task An_order_with_its_grace_period_still_running_is_not_expired()
    {
        var (eventId, typeId) = await ArrangeEventAsync();
        var order = await InsertAwaitingAsync(eventId, typeId, 20, graceEndsAt: Clock.GetUtcNow().AddMinutes(4));

        (await RunExpiryAsync()).Found.ShouldBe(0);
        (await StatusOfAsync(order)).ShouldBe("awaiting_payment");

        Clock.Advance(TimeSpan.FromMinutes(5));
        (await RunExpiryAsync()).Changed.ShouldBe(1);
        (await StatusOfAsync(order)).ShouldBe("expired");
    }

    [Fact]
    public async Task A_backlog_larger_than_the_batch_is_cleared_oldest_first_over_several_runs()
    {
        var (eventId, typeId) = await ArrangeEventAsync();
        var orders = new List<Guid>();
        for (var minutes = 60; minutes >= 30; minutes -= 6)
        {
            orders.Add(await InsertAwaitingAsync(eventId, typeId, placedMinutesAgo: minutes, quantity: 1));
        }

        var first = await RunExpiryAsync(batchSize: 2);

        first.ShouldBe(new(2, 2, 0, 0, false));
        (await StatusOfAsync(orders[0])).ShouldBe("expired");
        (await StatusOfAsync(orders[1])).ShouldBe("expired");
        (await StatusOfAsync(orders[2])).ShouldBe("awaiting_payment");
        (await RunExpiryAsync(batchSize: 2)).Changed.ShouldBe(2);
        (await RunExpiryAsync(batchSize: 2)).Changed.ShouldBe(2);
        (await RunExpiryAsync(batchSize: 2)).Found.ShouldBe(0);
        (await CountAsync("SELECT count(*) FROM orders WHERE status = 'expired'")).ShouldBe(orders.Count);
    }

    [Fact]
    public async Task After_a_multi_day_gap_every_run_handles_at_most_the_batch_and_the_end_state_equals_runs_on_time()
    {
        var (eventId, typeId) = await ArrangeEventAsync(quantity: 10_000);
        const int Backlog = 900;
        for (var n = 0; n < Backlog; n++)
        {
            await InsertAwaitingAsync(eventId, typeId, placedMinutesAgo: 3 * 24 * 60 + n, quantity: 1);
        }

        var runs = new List<int>();
        while (true)
        {
            var run = await RunExpiryAsync(batchSize: 400);
            run.Found.ShouldBeLessThanOrEqualTo(400);
            if (run.Found == 0)
            {
                break;
            }

            runs.Add(run.Changed);
        }

        runs.ShouldBe([400, 400, 100]);
        (await CountAsync("SELECT count(*) FROM orders WHERE status = 'expired'")).ShouldBe(Backlog);
        (await CountAsync("SELECT count(*) FROM audit_records WHERE action = 'order.expired'")).ShouldBe(Backlog);
    }

    [Fact]
    public async Task An_event_deleted_or_an_organizer_disabled_after_the_order_was_placed_still_has_the_order_expired_in_its_own_tenant()
    {
        var (eventId, typeId) = await ArrangeEventAsync();
        var (otherEvent, otherType) = await ArrangeEventAsync(TestData.OrganizerB);
        var deletedEvent = await InsertAwaitingAsync(eventId, typeId, 30);
        var suspended = await InsertAwaitingAsync(otherEvent, otherType, 30, TestData.OrganizerB);
        await TestData.SoftDeleteAsync(ConnectionString, eventId);
        await TestData.SetOrganizerStatusAsync(ConnectionString, TestData.OrganizerB, "Suspended");

        var result = await RunExpiryAsync();

        result.Changed.ShouldBe(2);
        (await TestData.ReadAuditRecordsAsync(ConnectionString, deletedEvent)).Single(a => a.Action == "order.expired").TenantId.ShouldBe(TestData.OrganizerA);
        (await TestData.ReadAuditRecordsAsync(ConnectionString, suspended)).Single(a => a.Action == "order.expired").TenantId.ShouldBe(TestData.OrganizerB);
    }

    [Fact]
    public async Task A_second_run_changes_nothing_and_writes_no_second_audit_record()
    {
        var (eventId, typeId) = await ArrangeEventAsync();
        var order = await InsertAwaitingAsync(eventId, typeId, 30);
        await RunExpiryAsync();

        var second = await RunExpiryAsync();

        second.ShouldBe(new(0, 0, 0, 0, false));
        (await AuditActionsAsync(order)).Count(a => a == "order.expired").ShouldBe(1);
    }

    [Fact]
    public async Task With_the_default_interval_and_skew_an_order_is_expired_within_65_seconds_of_its_hold_end()
    {
        var (eventId, typeId) = await ArrangeEventAsync();
        var order = await InsertAwaitingAsync(eventId, typeId, placedMinutesAgo: 0, holdMinutes: 15);
        var holdEnd = Clock.GetUtcNow().AddMinutes(15);

        // Runs every 60 seconds, the first one 30 seconds before the hold ends.
        Clock.Advance(TimeSpan.FromMinutes(15) - TimeSpan.FromSeconds(30));
        TimeSpan? expiredAfter = null;
        for (var run = 0; run < 4 && expiredAfter is null; run++)
        {
            await RunExpiryAsync();
            if (await StatusOfAsync(order) == "expired")
            {
                expiredAfter = Clock.GetUtcNow() - holdEnd;
            }

            Clock.Advance(TimeSpan.FromSeconds(60));
        }

        expiredAfter.ShouldNotBeNull();
        expiredAfter.Value.ShouldBeLessThanOrEqualTo(TimeSpan.FromSeconds(65));
    }
}
