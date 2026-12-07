using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Infrastructure.Messaging;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Acme.Ticketing.IntegrationTests.Messaging;

/// <summary>
/// Story 1 scenario 8, FR-1206, research R117 and R119 over the Memory transport: a consumer that keeps failing retries with growing gaps and
/// then leaves one dead event; other events and other organizers keep flowing; a replay request is republished to that consumer alone and its
/// effect happens once; a replayed row is not replayed again; removal refuses a row with a replay pending.
/// </summary>
public sealed class DeadEventFlowTests : IAsyncLifetime
{
    private readonly PublisherControl _control = new();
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

    private async Task<ApiFactory> StartAsync(bool workers, params IDomainEventConsumer[] consumers)
    {
        var factory = new ApiFactory(new ApiFactoryOptions
        {
            MessagingMode = MessagingTestMode.Off,
            Settings = MessagingTestHelpers.MemorySettings(workers, ("Messaging:Consumers:MaxAttempts", "3")),
            ConfigureServices = services =>
            {
                services.UseControllablePublisher(_control);
                services.Register(consumers);
            },
        });
        _factories.Add(factory);
        factory.CreateClient().Dispose();
        await factory.ResetDatabaseAsync();
        return factory;
    }

    private static async Task<IReadOnlyList<DeadEventRow>> DeadOfAsync(ApiFactory factory, Guid messageId) =>
        [.. (await MessagingTestHelpers.DeadAsync(factory.ConnectionString)).Where(d => d.MessageId == messageId)];

    private static Task WaitForDeadAsync(ApiFactory factory, Guid messageId) =>
        MessagingTestHelpers.WaitUntilAsync(async () => (await DeadOfAsync(factory, messageId)).Count == 1, "the dead event");

    private static async Task<T> WithServiceAsync<T>(ApiFactory factory, Func<DeadEventService, Task<T>> action)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<DeadEventService>());
    }

    [Fact]
    public async Task A_failing_consumer_retries_with_growing_gaps_and_then_leaves_one_dead_event_with_a_masked_reason()
    {
        var failing = new TimedFailingConsumer("failing");
        var factory = await StartAsync(true, failing);

        var id = await OutboxRows.InsertAsync(factory.ConnectionString, TestData.OrganizerA);
        await WaitForDeadAsync(factory, id);

        var dead = (await DeadOfAsync(factory, id)).ShouldHaveSingleItem();
        dead.Attempts.ShouldBe(3);
        dead.MessageId.ShouldBe(id);
        dead.TenantId.ShouldBe(TestData.OrganizerA);
        dead.Reason.ShouldStartWith("attempts-exhausted");
        dead.Reason.ShouldNotContain("@");
        var times = failing.TimesOf(id);
        times.Count.ShouldBe(3);
        var first = times[1] - times[0];
        var second = times[2] - times[1];
        first.ShouldBeGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(900));
        second.ShouldBeGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(1800));
        second.ShouldBeGreaterThan(first);
        (await MessagingTestHelpers.ConsumedAsync(factory.ConnectionString, "failing")).ShouldNotContain(c => c.MessageId == id);
    }

    [Fact]
    public async Task Other_events_and_other_organizers_keep_flowing_while_one_consumer_fails()
    {
        var failing = new FailingConsumer("failing");
        var recording = new RecordingConsumer("recording");
        var factory = await StartAsync(true, failing, recording);

        var ids = new List<Guid>
        {
            await OutboxRows.InsertAsync(factory.ConnectionString, TestData.OrganizerA),
            await OutboxRows.InsertAsync(factory.ConnectionString, TestData.OrganizerB),
            await OutboxRows.InsertAsync(factory.ConnectionString, TestData.OrganizerA, "order.cancelled"),
        };

        await MessagingTestHelpers.WaitUntilAsync(
            () => Task.FromResult(ids.All(id => recording.Received.Any(e => e.MessageId == id))), "the recording consumer to see all three events", TimeSpan.FromSeconds(5));
        recording.Received.Where(e => ids.Contains(e.MessageId)).Select(e => e.TenantId).Distinct().Count().ShouldBe(2);
        await factory.WaitUntilOutboxDrainedAsync();
    }

    [Fact]
    public async Task A_replay_reaches_the_failed_consumer_alone_and_its_effect_happens_once()
    {
        // Fails the first three calls (the attempt limit), then succeeds: the replay is its fourth call.
        var failing = new FailingConsumer("failing", failures: 3);
        var recording = new RecordingConsumer("recording");
        var factory = await StartAsync(true, failing, recording);
        var id = await OutboxRows.InsertAsync(factory.ConnectionString, TestData.OrganizerA);
        await WaitForDeadAsync(factory, id);
        await MessagingTestHelpers.WaitUntilAsync(() => Task.FromResult(recording.Received.Any(e => e.MessageId == id)), "the recording consumer");
        var deadId = (await DeadOfAsync(factory, id)).Single().Id;

        (await WithServiceAsync(factory, s => s.ReplayAsync(deadId, CancellationToken.None))).ShouldBeTrue();
        await MessagingTestHelpers.WaitUntilAsync(
            async () => (await DeadOfAsync(factory, id)).Single().ReplayedAt != null && failing.Received.Count(e => e.MessageId == id) >= 4, "the replay");
        await Task.Delay(600, TestContext.Current.CancellationToken);

        failing.Received.Count(e => e.MessageId == id).ShouldBe(4);
        recording.Received.Count(e => e.MessageId == id).ShouldBe(1, "other consumers never see a replay");
        _control.Published.Where(p => p.MessageId == id && p.Target == "failing").ShouldHaveSingleItem();
        (await MessagingTestHelpers.ConsumedAsync(factory.ConnectionString, "failing")).Single(c => c.MessageId == id).TenantId.ShouldBe(TestData.OrganizerA);

        // A replayed row is not replayed again, and a replayed row may be removed.
        (await WithServiceAsync(factory, s => s.ReplayAsync(deadId, CancellationToken.None))).ShouldBeFalse();
        (await WithServiceAsync(factory, s => s.RemoveAsync(deadId, CancellationToken.None))).ShouldBeTrue();
        (await DeadOfAsync(factory, id)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Removal_refuses_a_row_with_a_pending_replay()
    {
        var factory = await StartAsync(workers: false);
        var id = await OutboxRows.InsertAsync(factory.ConnectionString, TestData.OrganizerA, publishedAt: DateTimeOffset.UtcNow);
        var deadId = Guid.CreateVersion7();
        await using (var db = PostgresFixture.CreateDbContext(factory.ConnectionString, Guid.Empty))
        {
            db.DeadEvents.Add(new DeadEventRow
            {
                Id = deadId,
                TenantId = TestData.OrganizerA,
                Consumer = "failing",
                MessageId = id,
                Type = "order.paid",
                Reason = "attempts-exhausted",
                Attempts = 3,
                DeadAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        (await WithServiceAsync(factory, s => s.ReplayAsync(deadId, CancellationToken.None))).ShouldBeTrue();

        (await WithServiceAsync(factory, s => s.RemoveAsync(deadId, CancellationToken.None))).ShouldBeFalse();
        (await DeadOfAsync(factory, id)).ShouldHaveSingleItem();
    }

    /// <summary>Always fails; remembers when each call happened.</summary>
    private sealed class TimedFailingConsumer(string name) : TestConsumer(name, null)
    {
        private readonly List<(Guid Id, DateTimeOffset At)> _times = [];

        public IReadOnlyList<DateTimeOffset> TimesOf(Guid id)
        {
            lock (_times)
            {
                return [.. _times.Where(t => t.Id == id).Select(t => t.At)];
            }
        }

        protected override Task RunAsync(MessageEnvelope envelope, CancellationToken cancellationToken)
        {
            lock (_times)
            {
                _times.Add((envelope.MessageId, DateTimeOffset.UtcNow));
            }

            throw new InvalidOperationException("failed on purpose");
        }
    }
}
