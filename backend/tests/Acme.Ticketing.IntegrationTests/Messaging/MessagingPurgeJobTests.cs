using Acme.Ticketing.Application.Jobs;
using Acme.Ticketing.Infrastructure.Messaging;
using Acme.Ticketing.Infrastructure.Notifications;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Acme.Ticketing.IntegrationTests.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using static Acme.Ticketing.IntegrationTests.Infrastructure.OrderTestHelpers;

namespace Acme.Ticketing.IntegrationTests.Messaging;

/// <summary>FR-1209, research R120: the messaging purge deletes by the retention settings, never an unpublished row, in batches, across organizers.</summary>
public sealed class MessagingPurgeJobTests : JobTestBase
{
    private static readonly Guid OrganizerB = Guid.Parse("00000000-0000-0000-0000-0000000000b2");

    protected override IReadOnlyDictionary<string, string?> Settings { get; } = MessagingTestHelpers.MemorySettings(workers: false);

    private Task<JobRunResult> RunAsync(int batchSize = 5000) =>
        RunJobAsync<MessagingPurgeJob>(JobsOptions.MessagingPurgeName, batchSize, TestContext.Current.CancellationToken);

    private DateTimeOffset Ago(TimeSpan age) => Clock.GetUtcNow() - age;

    private Task<long> RowsAsync(string table) => CountAsync($"SELECT count(*) FROM {table}");

    private async Task<Guid> OutboxAsync(TimeSpan? publishedAge, Guid? tenantId = null) =>
        await OutboxRows.InsertAsync(ConnectionString, tenantId ?? TestData.OrganizerA, publishedAt: publishedAge is { } age ? Ago(age) : null);

    private async Task AddAsync(Action<Acme.Ticketing.Infrastructure.Persistence.TicketingDbContext> add)
    {
        await using var db = PostgresFixture.CreateDbContext(ConnectionString, Guid.Empty);
        add(db);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private static NotificationMessageRow Notification(DateTimeOffset createdAt, string status, Guid? tenantId = null) => new()
    {
        Id = Guid.CreateVersion7(),
        TenantId = tenantId ?? TestData.OrganizerA,
        Kind = "order-paid",
        Channel = "email",
        RecipientKind = "attendee",
        RecipientRef = Guid.NewGuid().ToString(),
        RecipientMasked = "a***@example.com",
        DedupeKey = Guid.NewGuid().ToString(),
        Status = status,
        NextAttemptAt = createdAt,
        CreatedAt = createdAt,
        UpdatedAt = createdAt,
        ExpiresAt = createdAt.AddHours(24),
    };

    [Fact]
    public async Task Only_published_outbox_rows_past_the_retention_are_deleted_and_an_unpublished_row_never()
    {
        var old = await OutboxAsync(TimeSpan.FromDays(8));
        var fresh = await OutboxAsync(TimeSpan.FromDays(6));
        var unpublished = await OutboxAsync(null);

        var result = await RunAsync();

        result.Changed.ShouldBe(1);
        var left = (await MessagingTestHelpers.OutboxAsync(ConnectionString)).Select(r => r.Id).ToList();
        left.ShouldNotContain(old);
        left.ShouldContain(fresh);
        left.ShouldContain(unpublished);
    }

    [Fact]
    public async Task An_old_published_row_with_a_dead_event_is_kept_until_the_dead_event_goes()
    {
        var id = await OutboxAsync(TimeSpan.FromDays(30), OrganizerB);
        await AddAsync(db => db.DeadEvents.Add(new DeadEventRow
        {
            Id = Guid.CreateVersion7(),
            TenantId = OrganizerB,
            Consumer = "recording",
            MessageId = id,
            Type = "order.paid",
            Reason = "x",
            Attempts = 5,
            DeadAt = Ago(TimeSpan.FromDays(10)),
        }));

        await RunAsync();
        (await RowsAsync("outbox_messages")).ShouldBe(1);

        await ExecuteAsync(ConnectionString, "DELETE FROM dead_events", null);
        await RunAsync();
        (await RowsAsync("outbox_messages")).ShouldBe(0);
    }

    [Fact]
    public async Task Consumed_records_go_after_their_retention_across_organizers()
    {
        await AddAsync(db =>
        {
            db.ConsumedMessages.Add(new ConsumedMessage { Consumer = "recording", MessageId = Guid.CreateVersion7(), TenantId = TestData.OrganizerA, ProcessedAt = Ago(TimeSpan.FromDays(15)) });
            db.ConsumedMessages.Add(new ConsumedMessage { Consumer = "recording", MessageId = Guid.CreateVersion7(), TenantId = OrganizerB, ProcessedAt = Ago(TimeSpan.FromDays(15)) });
            db.ConsumedMessages.Add(new ConsumedMessage { Consumer = "recording", MessageId = Guid.CreateVersion7(), TenantId = TestData.OrganizerA, ProcessedAt = Ago(TimeSpan.FromDays(13)) });
        });

        var result = await RunAsync();

        result.Changed.ShouldBe(2);
        (await RowsAsync("consumed_messages")).ShouldBe(1);
    }

    [Fact]
    public async Task Dead_events_go_after_ninety_days()
    {
        await AddAsync(db =>
        {
            db.DeadEvents.Add(new DeadEventRow { Id = Guid.CreateVersion7(), TenantId = TestData.OrganizerA, Consumer = "c", MessageId = Guid.CreateVersion7(), Type = "t", Reason = "r", Attempts = 5, DeadAt = Ago(TimeSpan.FromDays(91)) });
            db.DeadEvents.Add(new DeadEventRow { Id = Guid.CreateVersion7(), TenantId = TestData.OrganizerA, Consumer = "c", MessageId = Guid.CreateVersion7(), Type = "t", Reason = "r", Attempts = 5, DeadAt = Ago(TimeSpan.FromDays(89)) });
        });

        (await RunAsync()).Changed.ShouldBe(1);
        (await RowsAsync("dead_events")).ShouldBe(1);
    }

    [Fact]
    public async Task Finished_notification_records_and_old_daily_counts_go_by_their_settings()
    {
        await AddAsync(db =>
        {
            db.NotificationMessages.Add(Notification(Ago(TimeSpan.FromDays(31)), "sent"));
            db.NotificationMessages.Add(Notification(Ago(TimeSpan.FromDays(31)), "failed", OrganizerB));
            db.NotificationMessages.Add(Notification(Ago(TimeSpan.FromDays(31)), "retrying"));
            db.NotificationMessages.Add(Notification(Ago(TimeSpan.FromDays(29)), "sent"));
            var today = DateOnly.FromDateTime(Clock.GetUtcNow().UtcDateTime);
            db.NotificationDailyCounts.Add(new NotificationDailyCount { TenantId = TestData.OrganizerA, Day = today.AddDays(-41), Count = 3 });
            db.NotificationDailyCounts.Add(new NotificationDailyCount { TenantId = TestData.OrganizerA, Day = today.AddDays(-39), Count = 3 });
        });

        var result = await RunAsync();

        result.Changed.ShouldBe(3);
        (await RowsAsync("notification_messages")).ShouldBe(2);
        (await RowsAsync("notification_daily_counts")).ShouldBe(1);
    }

    [Fact]
    public async Task Sold_out_marks_of_deleted_ticket_types_go_and_those_of_live_ones_stay()
    {
        var (_, liveType) = await ArrangeEventAsync();
        await AddAsync(db =>
        {
            db.SoldOutMarks.Add(new SoldOutMark { TenantId = TestData.OrganizerA, TicketTypeId = liveType, Since = Ago(TimeSpan.FromDays(1)) });
            db.SoldOutMarks.Add(new SoldOutMark { TenantId = TestData.OrganizerA, TicketTypeId = Guid.CreateVersion7(), Since = Ago(TimeSpan.FromDays(1)) });
        });

        (await RunAsync()).Changed.ShouldBe(1);
        (await CountAsync($"SELECT count(*) FROM sold_out_marks WHERE ticket_type_id = '{liveType}'")).ShouldBe(1);
    }

    [Fact]
    public async Task A_backlog_is_deleted_in_batches_and_a_second_run_over_a_clean_table_changes_nothing()
    {
        await AddAsync(db =>
        {
            for (var i = 0; i < 1300; i++)
            {
                db.ConsumedMessages.Add(new ConsumedMessage { Consumer = "recording", MessageId = Guid.CreateVersion7(), TenantId = TestData.OrganizerA, ProcessedAt = Ago(TimeSpan.FromDays(20)) });
            }
        });

        (await RunAsync(batchSize: 1000)).Changed.ShouldBe(1000);
        (await RowsAsync("consumed_messages")).ShouldBe(300);
        (await RunAsync(batchSize: 1000)).Changed.ShouldBe(300);
        (await RunAsync()).Changed.ShouldBe(0);
    }

    [Fact]
    public async Task The_job_exists_only_while_messaging_is_enabled()
    {
        Factory.Services.GetServices<IHostedService>().OfType<Acme.Ticketing.Infrastructure.Jobs.JobHostedService>()
            .ShouldContain(s => s.JobName == JobsOptions.MessagingPurgeName);

        await using var off = new ApiFactory(new ApiFactoryOptions { MessagingMode = MessagingTestMode.Off });
        off.CreateClient().Dispose();
        off.Services.GetServices<IHostedService>().OfType<Acme.Ticketing.Infrastructure.Jobs.JobHostedService>()
            .ShouldNotContain(s => s.JobName == JobsOptions.MessagingPurgeName);
    }
}
