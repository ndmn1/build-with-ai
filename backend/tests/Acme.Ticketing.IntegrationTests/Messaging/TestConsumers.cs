using System.Collections.Concurrent;
using Acme.Ticketing.Application.Messaging;
using Microsoft.Extensions.DependencyInjection;

namespace Acme.Ticketing.IntegrationTests.Messaging;

/// <summary>Base of the consumers tests register in the factory (<see cref="TestConsumers.Register"/>).</summary>
public abstract class TestConsumer(string name, IReadOnlyList<string>? types) : IDomainEventConsumer
{
    private readonly ConcurrentQueue<MessageEnvelope> _received = new();

    public string Name { get; } = name;

    public IReadOnlyList<string> Types { get; } = types ?? TestConsumers.AllTypes;

    /// <summary>Every envelope handled, in arrival order (a retry appears again).</summary>
    public IReadOnlyList<MessageEnvelope> Received => [.. _received];

    /// <summary>Calls that ended without throwing.</summary>
    public int Succeeded => Volatile.Read(ref _succeeded);

    private int _succeeded;

    public async Task HandleAsync(MessageEnvelope envelope, CancellationToken cancellationToken)
    {
        _received.Enqueue(envelope);
        await RunAsync(envelope, cancellationToken);
        Interlocked.Increment(ref _succeeded);
    }

    /// <summary>Waits until <paramref name="count"/> calls have succeeded.</summary>
    public async Task WaitForSuccessAsync(int count, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(30));
        while (Succeeded < count)
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException($"Consumer '{Name}' handled {Succeeded} of {count} messages in time.");
            }

            await Task.Delay(50);
        }
    }

    protected abstract Task RunAsync(MessageEnvelope envelope, CancellationToken cancellationToken);
}

/// <summary>Records what it receives and succeeds.</summary>
public sealed class RecordingConsumer(string name = "recording", IReadOnlyList<string>? types = null) : TestConsumer(name, types)
{
    protected override Task RunAsync(MessageEnvelope envelope, CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Fails the first <c>failures</c> calls for each message ID, then succeeds. <c>int.MaxValue</c> fails forever (a dead event).</summary>
public sealed class FailingConsumer(string name = "failing", int failures = int.MaxValue, IReadOnlyList<string>? types = null) : TestConsumer(name, types)
{
    private readonly ConcurrentDictionary<Guid, int> _calls = new();

    protected override Task RunAsync(MessageEnvelope envelope, CancellationToken cancellationToken)
    {
        var call = _calls.AddOrUpdate(envelope.MessageId, 1, (_, n) => n + 1);
        return call <= failures ? throw new InvalidOperationException("The failing test consumer failed on purpose.") : Task.CompletedTask;
    }
}

/// <summary>Waits <c>delay</c> before it succeeds (honors cancellation), to hold a delivery open.</summary>
public sealed class SlowConsumer(TimeSpan delay, string name = "slow", IReadOnlyList<string>? types = null) : TestConsumer(name, types)
{
    protected override Task RunAsync(MessageEnvelope envelope, CancellationToken cancellationToken) => Task.Delay(delay, cancellationToken);
}

public static class TestConsumers
{
    public static readonly IReadOnlyList<string> AllTypes =
        ["ticket.purchased", "order.paid", "order.cancelled", "order.refunded", "order.expired", "checkin.admitted", "event.changed"];

    /// <summary>Registers the consumers as <see cref="IDomainEventConsumer"/>s, for <c>ApiFactoryOptions.ConfigureServices</c>.</summary>
    public static void Register(this IServiceCollection services, params IDomainEventConsumer[] consumers)
    {
        ArgumentNullException.ThrowIfNull(services);
        foreach (var consumer in consumers)
        {
            services.AddSingleton(consumer);
        }
    }
}
