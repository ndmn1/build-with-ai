using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Jobs;
using Acme.Ticketing.Application.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Acme.Ticketing.UnitTests.Application.Messaging;

/// <summary>Contracts/events.md "Delivery rules" 2 to 4, research R117 (FR-1205, FR-1206).</summary>
public sealed class ConsumerRunnerTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-7111-8111-111111111111");
    private static readonly Guid MessageId = Guid.Parse("22222222-2222-7222-8222-222222222222");

    private readonly Fakes _fakes = new();

    private static MessageEnvelope Envelope(Guid? tenant = null) =>
        new(MessageId, "corr-1", "order.paid", 1, DateTimeOffset.UtcNow, tenant ?? Tenant, new OrderEventData(Guid.NewGuid(), Guid.NewGuid(), []));

    private (ConsumerRunner Runner, MessagingTelemetry Telemetry) Build(Action<MessagingOptions>? configure = null)
    {
        var settings = new MessagingOptions();
        settings.Consumers.MaxAttempts = 3;
        settings.Consumers.RetryBaseSeconds = 10;
        settings.Consumers.RetryMaxSeconds = 25;
        configure?.Invoke(settings);
        var provider = new FakeProvider(
            new Dictionary<Type, object>
            {
                [typeof(IOrganizerDirectory)] = _fakes,
                [typeof(IOutboxStore)] = _fakes,
                [typeof(IConsumedMessages)] = _fakes,
                [typeof(IDeadEventStore)] = _fakes,
                [typeof(IConsumerTransaction)] = _fakes,
                [typeof(IEnumerable<IDomainEventConsumer>)] = new IDomainEventConsumer[] { _fakes },
            });
        _fakes.Provider = provider;
        var telemetry = new MessagingTelemetry();
        return (new ConsumerRunner(_fakes, provider, Options.Create(settings), telemetry, new FakeTimeProvider()), telemetry);
    }

    [Fact]
    public async Task A_good_delivery_checks_in_the_documented_order_and_acknowledges()
    {
        var (runner, _) = Build();

        var result = await runner.HandleAsync("recording", Envelope(), 1, TestContext.Current.CancellationToken);

        result.ShouldBe(ConsumerResult.Ack);
        _fakes.Calls.ShouldBe(["scope", "organizer-active", "outbox-exists", "begin", "record", "effect", "commit"]);
        _fakes.ScopeTenants.ShouldBe([Tenant]);
        _fakes.Dead.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_duplicate_is_acknowledged_without_running_the_effect()
    {
        _fakes.Recorded = false;
        var (runner, _) = Build();

        var result = await runner.HandleAsync("recording", Envelope(), 1, TestContext.Current.CancellationToken);

        result.ShouldBe(ConsumerResult.Ack);
        _fakes.Calls.ShouldNotContain("effect");
        _fakes.Calls.ShouldNotContain("commit");
    }

    [Theory]
    [InlineData(1, 10)]
    [InlineData(2, 20)]
    public async Task A_failing_effect_does_not_commit_and_gives_retry_with_a_doubling_delay_capped_by_the_maximum(int attempt, int seconds)
    {
        _fakes.EffectFailure = new InvalidOperationException("boom");
        var (runner, _) = Build();

        var result = await runner.HandleAsync("recording", Envelope(), attempt, TestContext.Current.CancellationToken);

        result.ShouldBe(ConsumerResult.Retry(TimeSpan.FromSeconds(seconds)));
        _fakes.Calls.ShouldNotContain("commit");
        _fakes.Dead.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_retry_delay_is_capped_by_the_maximum()
    {
        _fakes.EffectFailure = new InvalidOperationException("boom");
        var (runner, _) = Build(o => o.Consumers.MaxAttempts = 10);

        var result = await runner.HandleAsync("recording", Envelope(), 4, TestContext.Current.CancellationToken);

        result.ShouldBe(ConsumerResult.Retry(TimeSpan.FromSeconds(25)));
    }

    [Fact]
    public async Task A_failure_at_the_attempt_limit_is_dead_with_one_dead_event_and_a_masked_reason()
    {
        _fakes.EffectFailure = new InvalidOperationException("cannot mail jane.doe@example.org or +84 912 345 678");
        var (runner, _) = Build();

        var result = await runner.HandleAsync("recording", Envelope(), 3, TestContext.Current.CancellationToken);

        var dead = result.ShouldBeOfType<ConsumerDead>();
        var row = _fakes.Dead.ShouldHaveSingleItem();
        row.Reason.ShouldBe(dead.Reason);
        row.Reason.ShouldStartWith("attempts-exhausted");
        row.Reason.ShouldNotContain("jane.doe");
        row.Reason.ShouldNotContain("912 345");
        row.Attempts.ShouldBe(3);
        row.TenantId.ShouldBe(Tenant);
        row.MessageId.ShouldBe(MessageId);
        row.Consumer.ShouldBe("recording");
        row.Type.ShouldBe("order.paid");
    }

    [Fact]
    public async Task An_unsupported_version_is_dead_without_touching_any_store_but_the_dead_events()
    {
        var (runner, _) = Build();
        var envelope = Envelope() with { Version = 2 };

        var result = await runner.HandleAsync("recording", envelope, 1, TestContext.Current.CancellationToken);

        result.ShouldBeOfType<ConsumerDead>().Reason.ShouldBe("unsupported-version");
        _fakes.Calls.ShouldBeEmpty();
        _fakes.Dead.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task An_unreadable_body_is_dead_even_without_a_tenant()
    {
        var (runner, _) = Build();
        var envelope = MessageEnvelope.Unsupported(MessageId, "order.paid", 1, Guid.Empty, "unreadable-body");

        var result = await runner.HandleAsync("recording", envelope, 1, TestContext.Current.CancellationToken);

        result.ShouldBeOfType<ConsumerDead>().Reason.ShouldBe("unreadable-body");
        _fakes.Calls.ShouldBeEmpty();
        _fakes.Dead.ShouldHaveSingleItem().TenantId.ShouldBe(Guid.Empty);
    }

    [Fact]
    public async Task A_tenant_that_does_not_own_the_outbox_row_is_dead_and_the_effect_never_runs()
    {
        _fakes.OutboxExists = false;
        var (runner, _) = Build();

        var result = await runner.HandleAsync("recording", Envelope(), 1, TestContext.Current.CancellationToken);

        result.ShouldBeOfType<ConsumerDead>().Reason.ShouldBe("tenant-mismatch");
        _fakes.Calls.ShouldBe(["scope", "organizer-active", "outbox-exists"]);
        _fakes.Dead.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_suspended_or_deleted_organizer_is_acknowledged_without_effect_and_counted_as_skipped()
    {
        _fakes.OrganizerActive = false;
        var (runner, telemetry) = Build();
        var measurements = new List<(string Outcome, long Value)>();
        using var listener = new System.Diagnostics.Metrics.MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (ReferenceEquals(instrument.Meter, telemetry.Meter) && instrument.Name == "messaging.consumer.deliveries")
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
        {
            foreach (var tag in tags)
            {
                if (tag.Key == "outcome")
                {
                    measurements.Add(((string)tag.Value!, value));
                }
            }
        });
        listener.Start();

        var result = await runner.HandleAsync("recording", Envelope(), 1, TestContext.Current.CancellationToken);

        result.ShouldBe(ConsumerResult.Ack);
        _fakes.Calls.ShouldBe(["scope", "organizer-active"]);
        measurements.ShouldBe([("skipped", 1L)]);
    }

    [Fact]
    public async Task A_cancellation_at_shutdown_rethrows_without_a_retry_dead_event_or_commit()
    {
        using var stopping = new CancellationTokenSource();
        _fakes.EffectBehavior = async ct =>
        {
            await stopping.CancelAsync();
            ct.ThrowIfCancellationRequested();
        };
        var (runner, _) = Build();

        await Should.ThrowAsync<OperationCanceledException>(() => runner.HandleAsync("recording", Envelope(), 1, stopping.Token));

        _fakes.Calls.ShouldNotContain("commit");
        _fakes.Dead.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_scope_gets_the_correlation_id_of_the_envelope()
    {
        var (runner, _) = Build();

        await runner.HandleAsync("recording", Envelope(), 1, TestContext.Current.CancellationToken);

        _fakes.ScopeCorrelations.ShouldBe(["corr-1"]);
    }

    /// <summary>One object that fakes every port and records the order of calls.</summary>
    private sealed class Fakes : ITenantScopeFactory, IOrganizerDirectory, IOutboxStore, IConsumedMessages, IDeadEventStore, IConsumerTransaction, IDomainEventConsumer
    {
        public IServiceProvider Provider { get; set; } = null!;

        public List<string> Calls { get; } = [];

        public List<Guid> ScopeTenants { get; } = [];

        public List<string> ScopeCorrelations { get; } = [];

        public List<DeadEvent> Dead { get; } = [];

        public bool OrganizerActive { get; set; } = true;

        public bool OutboxExists { get; set; } = true;

        public bool Recorded { get; set; } = true;

        public Exception? EffectFailure { get; set; }

        public Func<CancellationToken, Task>? EffectBehavior { get; set; }

        public string Name => "recording";

        public IReadOnlyList<string> Types => ["order.paid"];

        public async Task<T> RunAsync<T>(Guid tenantId, string correlationId, Func<IServiceProvider, Task<T>> work)
        {
            Calls.Add("scope");
            ScopeTenants.Add(tenantId);
            ScopeCorrelations.Add(correlationId);
            return await work(Provider);
        }

        public Task<bool> IsActiveAsync(Guid organizerId, CancellationToken cancellationToken)
        {
            Calls.Add("organizer-active");
            return Task.FromResult(OrganizerActive);
        }

        public Task<bool> ExistsForTenantAsync(Guid messageId, Guid tenantId, CancellationToken cancellationToken)
        {
            Calls.Add("outbox-exists");
            return Task.FromResult(OutboxExists);
        }

        public Task BeginAsync(CancellationToken cancellationToken)
        {
            Calls.Add("begin");
            return Task.CompletedTask;
        }

        public Task<bool> TryRecordAsync(string consumer, Guid messageId, Guid tenantId, CancellationToken cancellationToken)
        {
            Calls.Add("record");
            return Task.FromResult(Recorded);
        }

        public async Task HandleAsync(MessageEnvelope envelope, CancellationToken cancellationToken)
        {
            Calls.Add("effect");
            if (EffectBehavior is not null)
            {
                await EffectBehavior(cancellationToken);
            }

            if (EffectFailure is not null)
            {
                throw EffectFailure;
            }
        }

        public Task CommitAsync(CancellationToken cancellationToken)
        {
            Calls.Add("commit");
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task AddAsync(DeadEvent deadEvent, CancellationToken cancellationToken)
        {
            Dead.Add(deadEvent);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<OutboxRecord>> ClaimAsync(int batchSize, DateTimeOffset now, string claimedBy, int claimSeconds, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task MarkPublishedAsync(Guid messageId, DateTimeOffset publishedAt, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task ReleaseAsync(Guid messageId, string reason, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<OutboxStats> PendingStatsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<DeadEvent>> ListAsync(DeadEventFilter filter, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<DeadEvent?> GetAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> RequestReplayAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<DeadEvent>> ClaimReplaysAsync(int batchSize, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task MarkReplayedAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> RemoveAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    /// <summary>A dictionary service provider that is also its own scope factory (the unit tests have no container).</summary>
    private sealed class FakeProvider(Dictionary<Type, object> services) : IServiceProvider, IServiceScopeFactory, IServiceScope
    {
        public IServiceProvider ServiceProvider => this;

        public object? GetService(Type serviceType) =>
            serviceType == typeof(IServiceScopeFactory) ? this : services.GetValueOrDefault(serviceType);

        public IServiceScope CreateScope() => this;

        public void Dispose()
        {
        }
    }
}
