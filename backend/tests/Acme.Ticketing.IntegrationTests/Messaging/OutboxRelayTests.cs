using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Infrastructure.Messaging;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Acme.Ticketing.IntegrationTests.Messaging;

/// <summary>
/// FR-1203, research R114 and R119 on the Memory transport: unpublished rows are published in id order and marked after the confirm, a
/// failed publish releases the row with a reason and is counted, two relays never lose a row, a crash between publish and mark republishes,
/// the breaker opens and a probe closes it, a replay request reaches only its consumer once, and rows recorded by a stopped host are
/// delivered by the next one. Real time with short settings; no host-wide fake clock, because every waiting loop would then need advancing.
/// </summary>
public sealed class OutboxRelayTests : IAsyncLifetime
{
    private readonly PublisherControl _control = new();
    private readonly RecordingConsumer _recording = new("recording");
    private readonly RecordingConsumer _other = new("other");
    private readonly List<ApiFactory> _factories = [];

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var factory in _factories)
        {
            await factory.DisposeAsync();
        }

        GC.SuppressFinalize(this);
    }

    private async Task<ApiFactory> StartAsync(bool workers = true, bool reset = true, params (string Key, string? Value)[] settings)
    {
        var factory = new ApiFactory(new ApiFactoryOptions
        {
            MessagingMode = MessagingTestMode.Off,
            Settings = MessagingTestHelpers.MemorySettings(workers, settings),
            ConfigureServices = services =>
            {
                services.UseControllablePublisher(_control);
                services.Register(_recording, _other);
            },
        });
        _factories.Add(factory);
        factory.CreateClient().Dispose();
        if (reset)
        {
            await factory.ResetDatabaseAsync();
        }

        return factory;
    }

    private static Task WaitForHandledAsync(TestConsumer consumer, IEnumerable<Guid> ids)
    {
        var wanted = ids.ToList();
        return MessagingTestHelpers.WaitUntilAsync(
            () => Task.FromResult(wanted.All(id => consumer.Received.Any(e => e.MessageId == id))), $"{consumer.Name} to handle {wanted.Count} messages");
    }

    private static async Task<OutboxMessage> RowAsync(ApiFactory factory, Guid id) =>
        (await MessagingTestHelpers.OutboxAsync(factory.ConnectionString)).Single(r => r.Id == id);

    [Fact]
    public async Task Unpublished_rows_are_published_in_id_order_and_marked_after_the_confirm()
    {
        var factory = await StartAsync();
        using var collector = new MeterCollector(factory.Services.GetRequiredService<MessagingTelemetry>().Meter);

        var ids = await OutboxRows.InsertManyAsync(factory.ConnectionString, TestData.OrganizerA, 5);
        await factory.WaitUntilOutboxDrainedAsync();

        // Uuid v7 ids compare byte by byte in the database, which is the order of their text form (not .NET Guid.CompareTo).
        _control.Published.Select(p => p.MessageId).Where(ids.Contains).ToList().ShouldBe([.. ids.OrderBy(i => i.ToString("N"), StringComparer.Ordinal)]);
        _control.Published.Where(p => ids.Contains(p.MessageId)).ShouldAllBe(p => p.Target == null);
        foreach (var id in ids)
        {
            var row = await RowAsync(factory, id);
            row.PublishedAt.ShouldNotBeNull();
            row.ClaimedUntil.ShouldBeNull();
        }

        await WaitForHandledAsync(_recording, ids);
        collector.Value("messaging.events.published").ShouldBeGreaterThanOrEqualTo(5);
    }

    [Fact]
    public async Task A_publish_failure_releases_the_row_with_a_reason_code_counts_a_failure_and_the_row_is_published_after_recovery()
    {
        var factory = await StartAsync();
        using var collector = new MeterCollector(factory.Services.GetRequiredService<MessagingTelemetry>().Meter);
        _control.Fail = true;
        _control.FailReason = "refused";

        var id = await OutboxRows.InsertAsync(factory.ConnectionString, TestData.OrganizerA);
        await MessagingTestHelpers.WaitUntilAsync(async () => (await RowAsync(factory, id)).Attempts >= 1, "a failed attempt");

        var failed = await RowAsync(factory, id);
        failed.PublishedAt.ShouldBeNull();
        failed.LastError.ShouldBe("refused");
        collector.Value("messaging.events.publish_failures", "reason=refused").ShouldBeGreaterThanOrEqualTo(1);

        _control.Fail = false;
        await factory.WaitUntilOutboxDrainedAsync();
        (await RowAsync(factory, id)).PublishedAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task Two_relays_claiming_at_once_publish_every_row_at_least_once()
    {
        var factory = await StartAsync();
        await using var second = factory.CreateCopy();
        _factories.Add(second);
        second.CreateClient().Dispose();

        var ids = await OutboxRows.InsertManyAsync(factory.ConnectionString, TestData.OrganizerA, 40);
        await factory.WaitUntilOutboxDrainedAsync();

        foreach (var id in ids)
        {
            _control.PublishedCount(id).ShouldBeGreaterThanOrEqualTo(1);
        }

        await WaitForHandledAsync(_recording, ids);
        (await MessagingTestHelpers.ConsumedAsync(factory.ConnectionString, "recording")).Count(c => ids.Contains(c.MessageId)).ShouldBe(40);
    }

    [Fact]
    public async Task A_crash_between_publish_and_mark_republishes_and_the_consumer_acts_once()
    {
        var factory = await StartAsync();
        var id = Guid.CreateVersion7();
        _control.ThrowAfterPublishing(id);

        await OutboxRows.InsertAsync(factory.ConnectionString, TestData.OrganizerA, id: id);
        await factory.WaitUntilOutboxDrainedAsync();

        _control.PublishedCount(id).ShouldBeGreaterThanOrEqualTo(2);
        await WaitForHandledAsync(_recording, [id]);
        await Task.Delay(500, TestContext.Current.CancellationToken);
        _recording.Received.Count(e => e.MessageId == id).ShouldBe(1, "the consumer acts once however often the row is published");
    }

    [Fact]
    public async Task The_breaker_opens_after_the_configured_failures_stops_claiming_and_a_probe_closes_it()
    {
        var factory = await StartAsync(true, true, ("Messaging:Outbox:BreakerFailures", "2"), ("Messaging:Outbox:BreakerOpenSeconds", "2"));
        var state = factory.Services.GetRequiredService<MessagingState>();
        var before = _control.Calls;
        _control.Fail = true;

        var id = await OutboxRows.InsertAsync(factory.ConnectionString, TestData.OrganizerA);
        await MessagingTestHelpers.WaitUntilAsync(() => Task.FromResult(state.Breaker.IsOpen), "the breaker to open");

        (_control.Calls - before).ShouldBe(2);
        var calls = _control.Calls;
        await Task.Delay(800, TestContext.Current.CancellationToken);
        _control.Calls.ShouldBe(calls, "an open breaker stops claiming");

        _control.Fail = false;
        await factory.WaitUntilOutboxDrainedAsync();
        state.Breaker.IsOpen.ShouldBeFalse();
        (await RowAsync(factory, id)).PublishedAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_replay_request_is_republished_once_to_that_consumer_alone_and_then_marked_replayed()
    {
        var factory = await StartAsync();
        var id = await OutboxRows.InsertAsync(factory.ConnectionString, TestData.OrganizerA, publishedAt: DateTimeOffset.UtcNow.AddMinutes(-5));
        var deadId = Guid.CreateVersion7();
        await using (var db = PostgresFixture.CreateDbContext(factory.ConnectionString, Guid.Empty))
        {
            db.DeadEvents.Add(new DeadEventRow
            {
                Id = deadId,
                TenantId = TestData.OrganizerA,
                Consumer = "recording",
                MessageId = id,
                Type = "order.paid",
                Reason = "attempts-exhausted",
                Attempts = 5,
                DeadAt = DateTimeOffset.UtcNow.AddMinutes(-4),
                ReplayRequestedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await MessagingTestHelpers.WaitUntilAsync(
            async () => (await MessagingTestHelpers.DeadAsync(factory.ConnectionString)).Single(d => d.Id == deadId).ReplayedAt != null, "the replay to be marked");
        await WaitForHandledAsync(_recording, [id]);
        await Task.Delay(600, TestContext.Current.CancellationToken);

        _control.Published.Where(p => p.MessageId == id).ShouldHaveSingleItem().Target.ShouldBe("recording");
        _other.Received.Count(e => e.MessageId == id).ShouldBe(0);
        _recording.Received.Count(e => e.MessageId == id).ShouldBe(1);
    }

    [Fact]
    public async Task Rows_recorded_by_a_host_that_stopped_before_relaying_are_delivered_by_the_next_host()
    {
        var first = await StartAsync(workers: false);
        var body = new { title = "Jazz", description = "Live", startsAt = DateTimeOffset.UtcNow.AddDays(30), endsAt = DateTimeOffset.UtcNow.AddDays(30).AddHours(3) };
        using var admin = first.CreateClient(TestTokens.DefaultAdmin());
        var created = JsonNode.Parse(await (await admin.PostAsJsonAsync("/api/v1/events", body, TestContext.Current.CancellationToken)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!["data"]!;
        var eventId = created["id"]!.GetValue<Guid>();
        (await admin.PutAsJsonAsync(
            $"/api/v1/events/{eventId}",
            new { title = "Renamed", description = "Live", startsAt = created["startsAt"]!.GetValue<string>(), endsAt = created["endsAt"]!.GetValue<string>(), version = 1 },
            TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
        (await MessagingTestHelpers.UnpublishedOutboxCountAsync(first.ConnectionString)).ShouldBe(1);
        _factories.Remove(first);
        await first.DisposeAsync();

        var next = await StartAsync(workers: true, reset: false);
        await next.WaitUntilOutboxDrainedAsync();

        await MessagingTestHelpers.WaitUntilAsync(
            () => Task.FromResult(_recording.Received.Any(e => e.Data is EventChangedData changed && changed.EventId == eventId)), "the recorded event to reach the consumer");
    }
}
