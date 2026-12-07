using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Infrastructure.Messaging;
using Acme.Ticketing.Infrastructure.Notifications;
using Acme.Ticketing.Infrastructure.Persistence;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Acme.Ticketing.IntegrationTests.Messaging;

/// <summary>
/// Research R117 against the real database: the consumed record and the effect share one transaction, a message runs once however
/// often or wherever it is delivered, the envelope's tenant is confirmed by the outbox row, and the handler's tenant scope comes from the
/// envelope (FR-1205, FR-1207, SC-1202). No relay or consumer host runs; each test hands deliveries to the runner itself.
/// </summary>
public sealed class ConsumerRunnerIntegrationTests : IAsyncLifetime
{
    private const string Consumer = "effect";

    private static int _dayCounter;

    private readonly Probe _probe = new();
    private ApiFactory _factory = null!;

    public async ValueTask InitializeAsync()
    {
        _factory = new ApiFactory(new ApiFactoryOptions
        {
            MessagingMode = MessagingTestMode.Off,
            ConfigureServices = Configure,
        });
        _factory.CreateClient().Dispose();
        await _factory.ResetDatabaseAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _factory.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    private void Configure(IServiceCollection services)
    {
        services.AddSingleton(_probe);
        services.AddScoped<IDomainEventConsumer>(sp => new EffectConsumer(
            sp.GetRequiredService<TicketingDbContext>(), sp.GetRequiredService<ITenantContext>(), sp.GetRequiredService<Probe>()));
    }

    private static async Task<MessageEnvelope> InsertOutboxRowAsync(string connectionString, Guid tenantId)
    {
        var id = Guid.CreateVersion7();
        await using var db = PostgresFixture.CreateDbContext(connectionString, Guid.Empty);
        db.OutboxMessages.Add(new OutboxMessage
        {
            Id = id,
            TenantId = tenantId,
            Type = "order.paid",
            OccurredAt = DateTimeOffset.UtcNow,
            CorrelationId = "corr-it",
            Payload = "{}",
        });
        await db.SaveChangesAsync();
        return new MessageEnvelope(id, "corr-it", "order.paid", 1, DateTimeOffset.UtcNow, tenantId, new OrderEventData(Guid.NewGuid(), Guid.NewGuid(), []));
    }

    private static async Task<int> EffectRowsAsync(string connectionString)
    {
        await using var db = PostgresFixture.CreateDbContext(connectionString, Guid.Empty);
        return await db.NotificationDailyCounts.IgnoreQueryFilters([TicketingDbContext.TenantFilter]).CountAsync();
    }

    private Task<ConsumerResult> DeliverAsync(ApiFactory factory, MessageEnvelope envelope, int attempt = 1) =>
        factory.Services.GetRequiredService<ConsumerRunner>().HandleAsync(Consumer, envelope, attempt, TestContext.Current.CancellationToken);

    [Fact]
    public async Task The_consumed_record_and_the_effect_commit_together()
    {
        var envelope = await InsertOutboxRowAsync(_factory.ConnectionString, TestData.OrganizerA);

        (await DeliverAsync(_factory, envelope)).ShouldBe(ConsumerResult.Ack);

        (await MessagingTestHelpers.ConsumedAsync(_factory.ConnectionString, Consumer)).ShouldHaveSingleItem().MessageId.ShouldBe(envelope.MessageId);
        (await EffectRowsAsync(_factory.ConnectionString)).ShouldBe(1);
    }

    [Fact]
    public async Task A_failing_effect_rolls_the_consumed_record_and_the_effect_back_together_and_asks_for_a_retry()
    {
        _probe.FailAfterWriting = true;
        var envelope = await InsertOutboxRowAsync(_factory.ConnectionString, TestData.OrganizerA);

        var result = await DeliverAsync(_factory, envelope);

        result.ShouldBeOfType<ConsumerRetry>();
        (await MessagingTestHelpers.ConsumedAsync(_factory.ConnectionString)).ShouldBeEmpty();
        (await EffectRowsAsync(_factory.ConnectionString)).ShouldBe(0);

        // The retry is allowed because nothing was recorded.
        _probe.FailAfterWriting = false;
        (await DeliverAsync(_factory, envelope, 2)).ShouldBe(ConsumerResult.Ack);
        (await EffectRowsAsync(_factory.ConnectionString)).ShouldBe(1);
    }

    [Fact]
    public async Task The_same_message_delivered_twice_runs_the_effect_once()
    {
        var envelope = await InsertOutboxRowAsync(_factory.ConnectionString, TestData.OrganizerA);

        (await DeliverAsync(_factory, envelope)).ShouldBe(ConsumerResult.Ack);
        (await DeliverAsync(_factory, envelope)).ShouldBe(ConsumerResult.Ack);

        (await EffectRowsAsync(_factory.ConnectionString)).ShouldBe(1);
        (await MessagingTestHelpers.ConsumedAsync(_factory.ConnectionString)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task The_same_message_delivered_to_two_copies_at_the_same_moment_runs_the_effect_once()
    {
        _probe.Hold = TimeSpan.FromMilliseconds(500);
        await using var second = _factory.CreateCopy();
        second.CreateClient().Dispose();
        var envelope = await InsertOutboxRowAsync(_factory.ConnectionString, TestData.OrganizerA);

        var results = await Task.WhenAll(DeliverAsync(_factory, envelope), DeliverAsync(second, envelope));

        results.ShouldAllBe(r => r == ConsumerResult.Ack);
        _probe.Calls.ShouldBe(1);
        (await EffectRowsAsync(_factory.ConnectionString)).ShouldBe(1);
        (await MessagingTestHelpers.ConsumedAsync(_factory.ConnectionString)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_tenant_in_the_envelope_that_does_not_own_the_outbox_row_is_dead()
    {
        var stored = await InsertOutboxRowAsync(_factory.ConnectionString, TestData.OrganizerA);
        var forged = stored with { TenantId = TestData.OrganizerB };

        var result = await DeliverAsync(_factory, forged);

        result.ShouldBeOfType<ConsumerDead>().Reason.ShouldBe("tenant-mismatch");
        _probe.Calls.ShouldBe(0);
        var dead = (await MessagingTestHelpers.DeadAsync(_factory.ConnectionString, Consumer)).ShouldHaveSingleItem();
        dead.TenantId.ShouldBe(TestData.OrganizerB);
        dead.MessageId.ShouldBe(stored.MessageId);
        (await MessagingTestHelpers.ConsumedAsync(_factory.ConnectionString)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_suspended_organizers_message_is_dropped_without_effect_record_or_dead_event()
    {
        var envelope = await InsertOutboxRowAsync(_factory.ConnectionString, TestData.OrganizerA);
        await TestData.SetOrganizerStatusAsync(_factory.ConnectionString, TestData.OrganizerA, "Suspended");

        (await DeliverAsync(_factory, envelope)).ShouldBe(ConsumerResult.Ack);

        _probe.Calls.ShouldBe(0);
        (await MessagingTestHelpers.ConsumedAsync(_factory.ConnectionString)).ShouldBeEmpty();
        (await MessagingTestHelpers.DeadAsync(_factory.ConnectionString)).ShouldBeEmpty();
    }

    [Fact]
    public async Task The_tenant_scope_of_the_handler_comes_from_the_envelope()
    {
        var a = await InsertOutboxRowAsync(_factory.ConnectionString, TestData.OrganizerA);
        var b = await InsertOutboxRowAsync(_factory.ConnectionString, TestData.OrganizerB);

        await DeliverAsync(_factory, a);
        await DeliverAsync(_factory, b);

        _probe.Tenants.ShouldBe([TestData.OrganizerA, TestData.OrganizerB]);
        var consumed = await MessagingTestHelpers.ConsumedAsync(_factory.ConnectionString, Consumer);
        consumed.Single(c => c.MessageId == a.MessageId).TenantId.ShouldBe(TestData.OrganizerA);
        consumed.Single(c => c.MessageId == b.MessageId).TenantId.ShouldBe(TestData.OrganizerB);
    }

    [Fact]
    public async Task A_dead_event_is_written_once_for_a_repeated_dead_delivery_with_the_reason_masked()
    {
        _probe.FailMessage = "cannot mail jane.doe@example.org";
        var envelope = await InsertOutboxRowAsync(_factory.ConnectionString, TestData.OrganizerA);

        (await DeliverAsync(_factory, envelope, 5)).ShouldBeOfType<ConsumerDead>();
        (await DeliverAsync(_factory, envelope, 5)).ShouldBeOfType<ConsumerDead>();

        var dead = (await MessagingTestHelpers.DeadAsync(_factory.ConnectionString, Consumer)).ShouldHaveSingleItem();
        dead.Attempts.ShouldBe(5);
        dead.Reason.ShouldNotContain("jane.doe");
    }

    public sealed class Probe
    {
        private int _calls;

        public List<Guid> Tenants { get; } = [];

        public int Calls => Volatile.Read(ref _calls);

        public bool FailAfterWriting { get; set; }

        public string? FailMessage { get; set; }

        public TimeSpan Hold { get; set; }

        public void Called(Guid tenantId)
        {
            Interlocked.Increment(ref _calls);
            lock (Tenants)
            {
                Tenants.Add(tenantId);
            }
        }
    }

    /// <summary>Writes a row through the scoped context (the effect), optionally holds the transaction open, optionally fails after writing.</summary>
    private sealed class EffectConsumer(TicketingDbContext db, ITenantContext tenant, Probe probe) : IDomainEventConsumer
    {
        public string Name => Consumer;

        public IReadOnlyList<string> Types => TestConsumers.AllTypes;

        public async Task HandleAsync(MessageEnvelope envelope, CancellationToken cancellationToken)
        {
            probe.Called(tenant.TenantId);
            db.NotificationDailyCounts.Add(new NotificationDailyCount
            {
                TenantId = tenant.TenantId,
                Day = new DateOnly(2030, 1, 1).AddDays(Interlocked.Increment(ref _dayCounter)),
                Count = 1,
            });
            await db.SaveChangesAsync(cancellationToken);
            if (probe.Hold > TimeSpan.Zero)
            {
                await Task.Delay(probe.Hold, cancellationToken);
            }

            if (probe.FailAfterWriting || probe.FailMessage is not null)
            {
                throw new InvalidOperationException(probe.FailMessage ?? "failed after writing");
            }
        }
    }

}
