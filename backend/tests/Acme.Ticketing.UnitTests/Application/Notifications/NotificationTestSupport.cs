using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Jobs;
using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Application.Notifications;
using Acme.Ticketing.Domain.DomainEvents;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Acme.Ticketing.UnitTests.Application.Notifications;

/// <summary>In-memory fakes of the notification ports, shared by the consumer, sold-out, cap and dispatcher tests.</summary>
internal sealed class FakeStore : INotificationStore
{
    public List<NotificationMessage> Rows { get; } = [];

    public HashSet<Guid> Marks { get; } = [];

    public Dictionary<DateOnly, int> Counts { get; } = [];

    public Dictionary<Guid, DateTimeOffset> ClaimedUntil { get; } = [];

    public List<Guid> Released { get; } = [];

    public Task<int> PlanAsync(IReadOnlyList<NotificationMessage> messages, CancellationToken cancellationToken)
    {
        var inserted = 0;
        foreach (var message in messages)
        {
            var duplicate = Rows.Exists(r => r.TenantId == message.TenantId
                && (r.EventMessageId ?? r.Id) == (message.EventMessageId ?? message.Id)
                && r.DedupeKey == message.DedupeKey);
            if (!duplicate)
            {
                Rows.Add(message);
                inserted++;
            }
        }

        return Task.FromResult(inserted);
    }

    public Task<IReadOnlyList<NotificationMessage>> ClaimDueAsync(
        int batchSize, IReadOnlyCollection<string> channels, DateTimeOffset now, string claimedBy, int claimSeconds, CancellationToken cancellationToken)
    {
        var due = Rows
            .Where(r => NotificationStatus.IsDue(r.Status) && r.NextAttemptAt <= now && channels.Contains(r.Channel)
                && (!ClaimedUntil.TryGetValue(r.Id, out var until) || until <= now))
            .OrderBy(r => r.NextAttemptAt)
            .Take(batchSize)
            .ToList();
        foreach (var row in due)
        {
            ClaimedUntil[row.Id] = now.AddSeconds(claimSeconds);
        }

        return Task.FromResult<IReadOnlyList<NotificationMessage>>(due);
    }

    public Task UpdateAsync(Guid id, NotificationUpdate update, CancellationToken cancellationToken)
    {
        var index = Rows.FindIndex(r => r.Id == id);
        var row = Rows[index];
        var terminal = update.Status is NotificationStatus.Sent or NotificationStatus.Failed;
        Rows[index] = row with
        {
            Status = update.Status,
            Attempts = update.Attempts,
            NextAttemptAt = update.NextAttemptAt,
            Reason = update.Reason,
            SentAt = update.SentAt ?? row.SentAt,
            ToAddress = terminal ? null : row.ToAddress,
        };
        ClaimedUntil.Remove(id);
        return Task.CompletedTask;
    }

    public Task ReleaseAsync(Guid id, DateTimeOffset nextAttemptAt, CancellationToken cancellationToken)
    {
        var index = Rows.FindIndex(r => r.Id == id);
        Rows[index] = Rows[index] with { NextAttemptAt = nextAttemptAt };
        ClaimedUntil.Remove(id);
        Released.Add(id);
        return Task.CompletedTask;
    }

    public Task<bool> RetryAsync(Guid id, DateTimeOffset now, DateTimeOffset newExpiry, CancellationToken cancellationToken)
    {
        var index = Rows.FindIndex(r => r.Id == id);
        if (index < 0 || !NotificationTransitions.CanRetry(Rows[index].Status))
        {
            return Task.FromResult(false);
        }

        var update = NotificationTransitions.Retry(now);
        Rows[index] = Rows[index] with { Status = update.Status, Attempts = 0, NextAttemptAt = now, ExpiresAt = newExpiry };
        return Task.FromResult(true);
    }

    public Task<NotificationMessage?> GetAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(Rows.Find(r => r.Id == id));

    public Task<(IReadOnlyList<NotificationMessage> Items, int TotalCount)> ListAsync(NotificationListQuery query, CancellationToken cancellationToken) =>
        Task.FromResult(((IReadOnlyList<NotificationMessage>)Rows, Rows.Count));

    public Task<IReadOnlyDictionary<string, long>> QueueDepthAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, long>>(Rows
            .Where(r => NotificationStatus.IsDue(r.Status) && r.NextAttemptAt <= now)
            .GroupBy(r => r.Channel)
            .ToDictionary(g => g.Key, g => (long)g.Count()));

    public Task<bool> TryIncrementDailyCountAsync(DateOnly day, int cap, CancellationToken cancellationToken)
    {
        var current = Counts.GetValueOrDefault(day);
        if (current >= cap)
        {
            return Task.FromResult(false);
        }

        Counts[day] = current + 1;
        return Task.FromResult(true);
    }

    public Task<bool> TryInsertSoldOutMarkAsync(Guid ticketTypeId, DateTimeOffset since, CancellationToken cancellationToken) =>
        Task.FromResult(Marks.Add(ticketTypeId));

    public Task DeleteSoldOutMarksAsync(IReadOnlyCollection<Guid> ticketTypeIds, CancellationToken cancellationToken)
    {
        Marks.ExceptWith(ticketTypeIds);
        return Task.CompletedTask;
    }

    public NotificationMessage Row(string kind, string channel, string? recipientKind = null) =>
        Rows.Single(r => r.Kind == kind && r.Channel == channel && (recipientKind is null || r.RecipientKind == recipientKind));
}

internal sealed class FakeSettings : INotificationSettingsReader
{
    public NotificationSettingsView Value { get; set; } = new(true, "en", "Acme Events", "support@org.example", "ACME", true, false);

    public Task<NotificationSettingsView> GetAsync(CancellationToken cancellationToken) => Task.FromResult(Value);
}

internal sealed class FakeContacts : IAttendeeContactReader
{
    public AttendeeContact? Value { get; set; } = new("buyer@example.com", null);

    public Task<AttendeeContact?> GetAsync(Guid orderId, CancellationToken cancellationToken) => Task.FromResult(Value);
}

internal sealed class FakeAlerts : IAlertPreferenceReader
{
    public List<AlertRecipient> Items { get; } = [];

    public Task<IReadOnlyList<AlertRecipient>> ListAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AlertRecipient>>(Items);

    public Task<AlertRecipient?> GetAsync(string userId, CancellationToken cancellationToken) => Task.FromResult(Items.Find(i => i.UserId == userId));
}

internal sealed class FakeOrganizers : IOrganizerDirectory
{
    public bool Active { get; set; } = true;

    public Task<bool> IsActiveAsync(Guid organizerId, CancellationToken cancellationToken) => Task.FromResult(Active);
}

internal sealed class FakeAvailability : ITicketAvailabilityReader
{
    public List<TicketTypeAvailability> Items { get; } = [];

    public Task<IReadOnlyList<TicketTypeAvailability>> GetForEventAsync(Guid eventId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TicketTypeAvailability>>(Items);
}

internal sealed class FakeContent : INotificationContentReader
{
    public static readonly Guid OrderId = Guid.Parse("aaaaaaaa-1111-7111-8111-111111111111");

    public EventContent Event { get; set; } = new(Guid.Parse("eeeeeeee-1111-7111-8111-111111111111"), "Summer Fest", new DateTimeOffset(2027, 7, 1, 18, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 7, 1, 23, 0, 0, TimeSpan.Zero), "Main Hall", "Europe/Berlin", "Acme Events");

    public OrderContent? Order { get; set; }

    public MessageEnvelope? Source { get; set; }

    public Dictionary<Guid, string> TicketTypeNames { get; } = [];

    public FakeContent()
    {
        Order = new OrderContent(OrderId, "ORD-1234", Event, [new TicketLine("General", "CODE-SECRET-123"), new TicketLine("VIP", "CODE-SECRET-456")]);
    }

    public Task<OrderContent?> GetOrderAsync(Guid orderId, CancellationToken cancellationToken) => Task.FromResult(Order);

    public Task<EventContent?> GetEventAsync(Guid eventId, CancellationToken cancellationToken) => Task.FromResult<EventContent?>(Event);

    public Task<MessageEnvelope?> GetSourceEventAsync(Guid eventMessageId, CancellationToken cancellationToken) => Task.FromResult(Source);

    public Task<string?> GetTicketTypeNameAsync(Guid ticketTypeId, CancellationToken cancellationToken) =>
        Task.FromResult(TicketTypeNames.GetValueOrDefault(ticketTypeId));
}

internal sealed class FakeZones : ITimeZoneConverter
{
    public DateTimeOffset ToZone(DateTimeOffset instant, string timeZoneId) => instant.ToOffset(TimeSpan.FromHours(2));
}

internal sealed class FakeSender(string channel) : INotificationSender
{
    public string Channel => channel;

    public Queue<SendOutcome> Outcomes { get; } = new();

    public SendOutcome Default { get; set; } = SendOutcome.Sent("ref-1");

    public List<OutgoingMessage> Sent { get; } = [];

    public Func<CancellationToken, Task>? Delay { get; set; }

    public async Task<SendOutcome> SendAsync(OutgoingMessage message, CancellationToken cancellationToken)
    {
        Sent.Add(message);
        if (Delay is not null)
        {
            await Delay(cancellationToken);
        }

        return Outcomes.Count > 0 ? Outcomes.Dequeue() : Default;
    }
}

/// <summary>Same semantics as the Infrastructure circuit breaker, with the thresholds of the notification options.</summary>
internal sealed class FakeBreaker(NotificationOptions options, TimeProvider clock) : IChannelBreaker
{
    // The dispatcher calls the breaker from parallel rows, so every access takes the lock (the real breaker is thread safe too).
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (int Failures, DateTimeOffset? OpenedAt, bool Probing)> _state = [];

    public ChannelBreakerState State(string channel)
    {
        lock (_gate)
        {
            return StateLocked(channel);
        }
    }

    private ChannelBreakerState StateLocked(string channel)
    {
        var (_, openedAt, _) = _state.GetValueOrDefault(channel);
        if (openedAt is null)
        {
            return ChannelBreakerState.Closed;
        }

        return clock.GetUtcNow() - openedAt < TimeSpan.FromSeconds(options.BreakerOpenSeconds) ? ChannelBreakerState.Open : ChannelBreakerState.HalfOpen;
    }

    public bool TryAcquire(string channel)
    {
        lock (_gate)
        {
            return TryAcquireLocked(channel);
        }
    }

    private bool TryAcquireLocked(string channel)
    {
        var current = StateLocked(channel);
        if (current == ChannelBreakerState.Closed)
        {
            return true;
        }

        var (failures, openedAt, probing) = _state[channel];
        if (current == ChannelBreakerState.Open || probing)
        {
            return false;
        }

        _state[channel] = (failures, openedAt, true);
        return true;
    }

    public void RecordSuccess(string channel)
    {
        lock (_gate)
        {
            _state.Remove(channel);
        }
    }

    public void RecordFailure(string channel)
    {
        lock (_gate)
        {
            RecordFailureLocked(channel);
        }
    }

    private void RecordFailureLocked(string channel)
    {
        var (failures, openedAt, _) = _state.GetValueOrDefault(channel);
        failures++;
        if (openedAt is not null || failures >= options.BreakerFailures)
        {
            _state[channel] = (failures, clock.GetUtcNow(), false);
        }
        else
        {
            _state[channel] = (failures, null, false);
        }
    }
}

internal sealed class FakeProvider(Dictionary<Type, object> services) : IServiceProvider, IServiceScopeFactory, IServiceScope, ITenantScopeFactory
{
    public List<Guid> ScopeTenants { get; } = [];

    public IServiceProvider ServiceProvider => this;

    public object? GetService(Type serviceType) => serviceType == typeof(IServiceScopeFactory) ? this : services.GetValueOrDefault(serviceType);

    public IServiceScope CreateScope() => this;

    public Task<T> RunAsync<T>(Guid tenantId, string correlationId, Func<IServiceProvider, Task<T>> work)
    {
        ScopeTenants.Add(tenantId);
        return work(this);
    }

    public void Dispose()
    {
    }
}

internal static class NotificationFixtures
{
    public static readonly Guid Tenant = Guid.Parse("11111111-1111-7111-8111-111111111111");

    public static readonly Guid MessageId = Guid.Parse("22222222-2222-7222-8222-222222222222");

    public static readonly Guid EventId = Guid.Parse("eeeeeeee-1111-7111-8111-111111111111");

    public static MessageEnvelope Envelope(string type, EventData data, Guid? messageId = null) =>
        new(messageId ?? MessageId, "corr-1", type, 1, DateTimeOffset.UtcNow, Tenant, data);

    public static MessageEnvelope Paid(params Guid[] ticketTypes) =>
        Envelope("order.paid", new OrderEventData(FakeContent.OrderId, EventId, [.. ticketTypes.Select(t => new TicketTypeQuantity(t, 1))]));

    public static NotificationOptions NewOptions(Action<NotificationOptions>? configure = null)
    {
        var options = new NotificationOptions { Enabled = true };
        configure?.Invoke(options);
        return options;
    }

    public static AlertRecipient Alert(string userId, string email, params AlertSubscriptionView[] subscriptions) => new(userId, email, "+84901234567", subscriptions);

    public static AlertSubscriptionView Sub(string kind, string channel = "email", params string[] changeKinds) => new(kind, channel, changeKinds);

    public static FakeTimeProvider Clock() => new(new DateTimeOffset(2027, 1, 10, 9, 0, 0, TimeSpan.Zero));
}

internal sealed class FakeTemplateSource : ITemplateSource
{
    public Dictionary<string, string> Files { get; } = new(StringComparer.Ordinal);

    public List<string> Reads { get; } = [];

    public string? Read(string relativePath)
    {
        Reads.Add(relativePath);
        return Files.GetValueOrDefault(relativePath);
    }
}

/// <summary>A dispatcher over fakes: one tenant scope provider, a clock, the circuit breaker of the options.</summary>
internal sealed class DispatcherHarness
{
    public DispatcherHarness(Action<NotificationOptions>? configure = null, params INotificationSender[] extraSenders)
    {
        Clock = NotificationFixtures.Clock();
        Options = NotificationFixtures.NewOptions(configure);
        Store = new FakeStore();
        Email = new FakeSender("email");
        Sms = new FakeSender("sms");
        Breaker = new FakeBreaker(Options, Clock);
        Templates = new FakeTemplateSource();
        Telemetry = new NotificationTelemetry();
        var senders = new List<INotificationSender> { Email, Sms };
        senders.AddRange(extraSenders);
        Provider = new FakeProvider(
            new Dictionary<Type, object>
            {
                [typeof(INotificationStore)] = Store,
                [typeof(IOrganizerDirectory)] = Organizers,
                [typeof(INotificationSettingsReader)] = Settings,
                [typeof(IAttendeeContactReader)] = Contacts,
                [typeof(IAlertPreferenceReader)] = Alerts,
                [typeof(INotificationContentReader)] = Content,
                [typeof(IEnumerable<INotificationSender>)] = senders.ToArray(),
            });
        Renderer = new TemplateRenderer(new TemplateCatalog(Templates), new FakeZones(), Microsoft.Extensions.Options.Options.Create(Options));
        Dispatcher = new NotificationDispatcher(
            Provider, Provider, Breaker, Renderer, Microsoft.Extensions.Options.Options.Create(Options), Telemetry, Clock, () => 1.0);
    }

    public Microsoft.Extensions.Time.Testing.FakeTimeProvider Clock { get; }

    public NotificationOptions Options { get; }

    public FakeStore Store { get; }

    public FakeSender Email { get; }

    public FakeSender Sms { get; }

    public FakeBreaker Breaker { get; }

    public FakeTemplateSource Templates { get; }

    public NotificationTelemetry Telemetry { get; }

    public FakeOrganizers Organizers { get; } = new();

    public FakeSettings Settings { get; } = new();

    public FakeContacts Contacts { get; } = new();

    public FakeAlerts Alerts { get; } = new();

    public FakeContent Content { get; } = new();

    public FakeProvider Provider { get; }

    public TemplateRenderer Renderer { get; }

    public NotificationDispatcher Dispatcher { get; }

    public NotificationMessage Queue(
        string channel = "email",
        string kind = "order-paid",
        string recipientKind = "attendee",
        string? recipientRef = null,
        string status = "queued",
        int attempts = 0,
        string? toAddress = null,
        string? dedupeSuffix = null)
    {
        var now = Clock.GetUtcNow();
        var id = Guid.CreateVersion7();
        var row = new NotificationMessage(
            id, NotificationFixtures.Tenant, NotificationFixtures.MessageId, kind, channel, recipientKind, recipientRef ?? FakeContent.OrderId.ToString(), "m***",
            $"{kind}:{recipientKind}:{recipientRef ?? FakeContent.OrderId.ToString()}:{channel}{dedupeSuffix}:{id}", toAddress, status, attempts, now, null, now, null, now.AddHours(Options.MessageTtlHours));
        Store.Rows.Add(row);
        return row;
    }

    public NotificationMessage Row(Guid id) => Store.Rows.Single(r => r.Id == id);

    public Task<DispatchResult> RunAsync() => Dispatcher.DispatchOnceAsync("worker-1", TestContext.Current.CancellationToken);
}
