using System.Collections.Concurrent;
using Acme.Ticketing.Application.Jobs;
using Acme.Ticketing.Application.Notifications;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Acme.Ticketing.IntegrationTests.Notifications;

/// <summary>
/// T060 (FR-1217, FR-1206): the notification store against PostgreSQL. A host with the workers off, so nothing but the test touches the rows.
/// </summary>
public sealed class NotificationStoreTests : IAsyncLifetime
{
    private readonly ApiFactory _factory = NotificationTestSupport.NewFactory(
        NotificationTestSupport.Settings(more: ("Messaging:WorkersEnabled", "false")));

    public async ValueTask InitializeAsync()
    {
        _factory.CreateClient().Dispose();
        await _factory.ResetDatabaseAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _factory.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    private static NotificationMessage Row(
        Guid tenantId, string status = "queued", Guid? eventMessageId = null, string? dedupeKey = null, DateTimeOffset? due = null, string channel = "email", string? to = null)
    {
        var now = DateTimeOffset.UtcNow;
        var id = Guid.CreateVersion7();
        return new NotificationMessage(
            id, tenantId, eventMessageId ?? Guid.CreateVersion7(), "order-paid", channel, "attendee", id.ToString(), "a***@e***.example", dedupeKey ?? $"key-{id}", to,
            status, 0, due ?? now.AddSeconds(-5), null, now, null, now.AddHours(24));
    }

    private Task<T> InTenantAsync<T>(Guid tenantId, Func<INotificationStore, Task<T>> work) =>
        _factory.Services.GetRequiredService<ITenantScopeFactory>().RunAsync(
            tenantId, Guid.NewGuid().ToString("N"), provider => work(provider.GetRequiredService<INotificationStore>()));

    private async Task<T> AcrossTenantsAsync<T>(Func<INotificationStore, Task<T>> work)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<INotificationStore>());
    }

    private async Task<IReadOnlyList<Acme.Ticketing.Infrastructure.Notifications.NotificationMessageRow>> RowsAsync() =>
        await NotificationTestSupport.RowsAsync(_factory);

    [Fact]
    public async Task Planning_the_same_event_twice_creates_one_row()
    {
        var eventMessage = Guid.CreateVersion7();
        var first = Row(TestData.OrganizerA, eventMessageId: eventMessage, dedupeKey: "order-paid:attendee:o1:email");
        var again = Row(TestData.OrganizerA, eventMessageId: eventMessage, dedupeKey: "order-paid:attendee:o1:email");

        (await InTenantAsync(TestData.OrganizerA, s => s.PlanAsync([first], TestContext.Current.CancellationToken))).ShouldBe(1);
        (await InTenantAsync(TestData.OrganizerA, s => s.PlanAsync([again], TestContext.Current.CancellationToken))).ShouldBe(0);

        (await RowsAsync()).ShouldHaveSingleItem().Id.ShouldBe(first.Id);
    }

    [Fact]
    public async Task The_same_dedupe_key_for_another_event_or_another_organizer_is_a_new_row()
    {
        await InTenantAsync(TestData.OrganizerA, s => s.PlanAsync([Row(TestData.OrganizerA, dedupeKey: "k"), Row(TestData.OrganizerA, dedupeKey: "k")], TestContext.Current.CancellationToken));
        await InTenantAsync(TestData.OrganizerB, s => s.PlanAsync([Row(TestData.OrganizerB, dedupeKey: "k")], TestContext.Current.CancellationToken));

        (await RowsAsync()).Count.ShouldBe(3);
    }

    [Fact]
    public async Task Two_dispatcher_copies_claiming_at_once_never_take_the_same_row()
    {
        var planned = Enumerable.Range(0, 120).Select(i => Row(i % 2 == 0 ? TestData.OrganizerA : TestData.OrganizerB)).ToList();
        foreach (var group in planned.GroupBy(r => r.TenantId))
        {
            await InTenantAsync(group.Key, s => s.PlanAsync([.. group], TestContext.Current.CancellationToken));
        }

        var claimed = new ConcurrentBag<Guid>();
        var now = DateTimeOffset.UtcNow;
        var copies = Enumerable.Range(0, 2).Select(copy => Task.Run(async () =>
        {
            while (true)
            {
                var batch = await AcrossTenantsAsync(s => s.ClaimDueAsync(7, ["email"], now, $"copy-{copy}", 60, TestContext.Current.CancellationToken));
                if (batch.Count == 0)
                {
                    return;
                }

                foreach (var row in batch)
                {
                    claimed.Add(row.Id);
                }
            }
        }));
        await Task.WhenAll(copies);

        claimed.Count.ShouldBe(120);
        claimed.Distinct().Count().ShouldBe(120);
        (await AcrossTenantsAsync(s => s.ClaimDueAsync(10, ["email"], now, "copy-3", 60, TestContext.Current.CancellationToken))).ShouldBeEmpty("claims hold until they lapse");
    }

    [Fact]
    public async Task A_claim_that_lapsed_can_be_taken_again()
    {
        await InTenantAsync(TestData.OrganizerA, s => s.PlanAsync([Row(TestData.OrganizerA)], TestContext.Current.CancellationToken));
        var now = DateTimeOffset.UtcNow;

        (await AcrossTenantsAsync(s => s.ClaimDueAsync(10, ["email"], now, "copy-1", 30, TestContext.Current.CancellationToken))).ShouldHaveSingleItem();
        (await AcrossTenantsAsync(s => s.ClaimDueAsync(10, ["email"], now.AddSeconds(10), "copy-2", 30, TestContext.Current.CancellationToken))).ShouldBeEmpty();

        (await AcrossTenantsAsync(s => s.ClaimDueAsync(10, ["email"], now.AddSeconds(31), "copy-2", 30, TestContext.Current.CancellationToken))).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_claim_takes_only_due_queued_or_retrying_rows_of_the_asked_channels()
    {
        var now = DateTimeOffset.UtcNow;
        await InTenantAsync(TestData.OrganizerA, s => s.PlanAsync(
            [
                Row(TestData.OrganizerA),
                Row(TestData.OrganizerA, status: "retrying"),
                Row(TestData.OrganizerA, status: "sent"),
                Row(TestData.OrganizerA, status: "skipped"),
                Row(TestData.OrganizerA, due: now.AddHours(1)),
                Row(TestData.OrganizerA, channel: "sms"),
            ],
            TestContext.Current.CancellationToken));

        var claimed = await AcrossTenantsAsync(s => s.ClaimDueAsync(10, ["email"], now, "copy", 60, TestContext.Current.CancellationToken));

        claimed.Count.ShouldBe(2);
        claimed.ShouldAllBe(r => r.Channel == "email" && (r.Status == "queued" || r.Status == "retrying"));
    }

    [Fact]
    public async Task The_daily_count_stays_exact_under_twenty_parallel_calls()
    {
        var day = DateOnly.FromDateTime(DateTime.UtcNow);

        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ =>
            Task.Run(() => InTenantAsync(TestData.OrganizerA, s => s.TryIncrementDailyCountAsync(day, 12, TestContext.Current.CancellationToken)))));

        results.Count(r => r).ShouldBe(12);
        (await OrderTestHelpers.ScalarAsync<int>(_factory.ConnectionString, "SELECT count FROM notification_daily_counts")).ShouldBe(12);
        (await InTenantAsync(TestData.OrganizerA, s => s.TryIncrementDailyCountAsync(day, 12, TestContext.Current.CancellationToken))).ShouldBeFalse();
        (await InTenantAsync(TestData.OrganizerB, s => s.TryIncrementDailyCountAsync(day, 12, TestContext.Current.CancellationToken))).ShouldBeTrue("the count is per organizer");
        (await InTenantAsync(TestData.OrganizerA, s => s.TryIncrementDailyCountAsync(day.AddDays(1), 12, TestContext.Current.CancellationToken))).ShouldBeTrue("a new UTC day starts at zero");
    }

    [Fact]
    public async Task The_due_index_can_serve_the_claim_query()
    {
        await using var connection = new NpgsqlConnection(_factory.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using (var fill = new NpgsqlCommand(
            """
            INSERT INTO notification_messages (id, tenant_id, kind, channel, recipient_kind, recipient_ref, recipient_masked, dedupe_key, status, attempts,
                                               next_attempt_at, created_at, updated_at, expires_at)
            SELECT gen_random_uuid(), @tenant, 'order-paid', 'email', 'attendee', g::text, '***', 'bulk-' || g, 'sent', 1, now(), now(), now(), now() + interval '1 day'
            FROM generate_series(1, 20000) g
            """,
            connection))
        {
            fill.Parameters.AddWithValue("tenant", TestData.OrganizerA);
            await fill.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await using (var analyze = new NpgsqlCommand("ANALYZE notification_messages", connection))
        {
            await analyze.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await using var explain = new NpgsqlCommand(
            """
            EXPLAIN SELECT id FROM notification_messages
            WHERE status IN ('queued', 'retrying') AND next_attempt_at <= now() AND channel = ANY(ARRAY['email'])
              AND (claimed_until IS NULL OR claimed_until < now())
            ORDER BY next_attempt_at, id LIMIT 50
            """,
            connection);
        var plan = new List<string>();
        await using (var reader = await explain.ExecuteReaderAsync(TestContext.Current.CancellationToken))
        {
            while (await reader.ReadAsync(TestContext.Current.CancellationToken))
            {
                plan.Add(reader.GetString(0));
            }
        }

        string.Join('\n', plan).ShouldContain("ix_notification_due");
    }

    [Fact]
    public async Task One_organizers_failing_rows_do_not_hold_back_another_organizers_row()
    {
        var now = DateTimeOffset.UtcNow;
        var failing = Enumerable.Range(0, 5).Select(i => Row(TestData.OrganizerA, due: now.AddSeconds(-60 + i))).ToList();
        await InTenantAsync(TestData.OrganizerA, s => s.PlanAsync(failing, TestContext.Current.CancellationToken));
        var other = Row(TestData.OrganizerB, due: now.AddSeconds(-1));
        await InTenantAsync(TestData.OrganizerB, s => s.PlanAsync([other], TestContext.Current.CancellationToken));

        var first = await AcrossTenantsAsync(s => s.ClaimDueAsync(5, ["email"], now, "copy", 60, TestContext.Current.CancellationToken));
        first.ShouldAllBe(r => r.TenantId == TestData.OrganizerA);
        foreach (var row in first)
        {
            await AcrossTenantsAsync(async s =>
            {
                await s.UpdateAsync(row.Id, new NotificationUpdate("retrying", 1, now.AddHours(1), "provider-unavailable", null), TestContext.Current.CancellationToken);
                return 0;
            });
        }

        var second = await AcrossTenantsAsync(s => s.ClaimDueAsync(5, ["email"], now, "copy", 60, TestContext.Current.CancellationToken));

        second.ShouldHaveSingleItem().Id.ShouldBe(other.Id);
    }

    [Fact]
    public async Task Recording_a_result_clears_the_claim_and_the_test_address_and_a_retry_only_revives_a_failed_row()
    {
        var test = Row(TestData.OrganizerA, to: "me@example.test");
        await InTenantAsync(TestData.OrganizerA, s => s.PlanAsync([test], TestContext.Current.CancellationToken));
        var now = DateTimeOffset.UtcNow;
        await AcrossTenantsAsync(s => s.ClaimDueAsync(5, ["email"], now, "copy", 60, TestContext.Current.CancellationToken));

        await AcrossTenantsAsync(async s =>
        {
            await s.UpdateAsync(test.Id, new NotificationUpdate("sent", 1, now, null, now), TestContext.Current.CancellationToken);
            return 0;
        });

        var sent = (await RowsAsync()).Single();
        sent.Status.ShouldBe("sent");
        sent.ToAddress.ShouldBeNull();
        sent.ClaimedBy.ShouldBeNull();
        sent.SentAt.ShouldNotBeNull();
        (await InTenantAsync(TestData.OrganizerA, s => s.RetryAsync(test.Id, now, now.AddHours(24), TestContext.Current.CancellationToken))).ShouldBeFalse("a sent message is terminal");

        await AcrossTenantsAsync(async s =>
        {
            await s.UpdateAsync(test.Id, new NotificationUpdate("failed", 3, now, "expired", null), TestContext.Current.CancellationToken);
            return 0;
        });
        (await InTenantAsync(TestData.OrganizerB, s => s.RetryAsync(test.Id, now, now.AddHours(24), TestContext.Current.CancellationToken))).ShouldBeFalse("another organizer cannot retry it");
        (await InTenantAsync(TestData.OrganizerA, s => s.RetryAsync(test.Id, now, now.AddHours(24), TestContext.Current.CancellationToken))).ShouldBeTrue();
        var retried = (await RowsAsync()).Single();
        (retried.Status, retried.Attempts, retried.Reason).ShouldBe(("queued", 0, null));
    }

    [Fact]
    public async Task Sold_out_marks_are_inserted_once_and_deleted_by_ticket_type()
    {
        var type = Guid.CreateVersion7();

        (await InTenantAsync(TestData.OrganizerA, s => s.TryInsertSoldOutMarkAsync(type, DateTimeOffset.UtcNow, TestContext.Current.CancellationToken))).ShouldBeTrue();
        (await InTenantAsync(TestData.OrganizerA, s => s.TryInsertSoldOutMarkAsync(type, DateTimeOffset.UtcNow, TestContext.Current.CancellationToken))).ShouldBeFalse();
        await InTenantAsync(TestData.OrganizerA, async s =>
        {
            await s.DeleteSoldOutMarksAsync([type], TestContext.Current.CancellationToken);
            return 0;
        });

        (await InTenantAsync(TestData.OrganizerA, s => s.TryInsertSoldOutMarkAsync(type, DateTimeOffset.UtcNow, TestContext.Current.CancellationToken))).ShouldBeTrue();
    }

    [Fact]
    public async Task The_queue_depth_counts_due_rows_per_channel_across_organizers()
    {
        var now = DateTimeOffset.UtcNow;
        await InTenantAsync(TestData.OrganizerA, s => s.PlanAsync([Row(TestData.OrganizerA), Row(TestData.OrganizerA, channel: "sms"), Row(TestData.OrganizerA, status: "sent")], TestContext.Current.CancellationToken));
        await InTenantAsync(TestData.OrganizerB, s => s.PlanAsync([Row(TestData.OrganizerB), Row(TestData.OrganizerB, due: now.AddHours(1))], TestContext.Current.CancellationToken));

        var depth = await AcrossTenantsAsync(s => s.QueueDepthAsync(now, TestContext.Current.CancellationToken));

        depth["email"].ShouldBe(2);
        depth["sms"].ShouldBe(1);
    }
}
