using System.Collections.Concurrent;
using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Infrastructure.Messaging;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Acme.Ticketing.IntegrationTests.Messaging;

/// <summary>Research R115: the in-process transport follows the same delivery, delay and target rules as the broker. Correct for one copy only.</summary>
public sealed class MemoryMessageBusTests : IDisposable
{
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly MemoryMessageBus _bus;

    public MemoryMessageBusTests() => _bus = new MemoryMessageBus(_clock, NullLogger<MemoryMessageBus>.Instance);

    public void Dispose() => _bus.Dispose();

    private static MessageEnvelope Envelope(string type = "order.paid") =>
        new(Guid.CreateVersion7(), "corr", type, 1, DateTimeOffset.UtcNow, Guid.NewGuid(), new OrderEventData(Guid.NewGuid(), Guid.NewGuid(), []));

    private static Func<MessageEnvelope, int, CancellationToken, Task<ConsumerResult>> Recording(ConcurrentQueue<(Guid Id, int Attempt)> into, Func<int, ConsumerResult>? result = null) =>
        (envelope, attempt, _) =>
        {
            into.Enqueue((envelope.MessageId, attempt));
            return Task.FromResult(result?.Invoke(attempt) ?? ConsumerResult.Ack);
        };

    private static Task WaitForAsync(Func<bool> condition, string what) =>
        MessagingTestHelpers.WaitUntilAsync(() => Task.FromResult(condition()), what, TimeSpan.FromSeconds(10));

    [Fact]
    public async Task Publish_reaches_each_subscriber_whose_types_match()
    {
        var notifications = new ConcurrentQueue<(Guid, int)>();
        var live = new ConcurrentQueue<(Guid, int)>();
        var checkInsOnly = new ConcurrentQueue<(Guid, int)>();
        _bus.Start("notifications", ["order.paid", "order.refunded"], Recording(notifications));
        _bus.Start("live-updates", ["order.paid"], Recording(live));
        _bus.Start("check-ins", ["checkin.admitted"], Recording(checkInsOnly));
        var envelope = Envelope();

        await _bus.PublishAsync(envelope, null, TestContext.Current.CancellationToken);

        await WaitForAsync(() => notifications.Count == 1 && live.Count == 1, "both matching subscribers");
        notifications.Single().ShouldBe((envelope.MessageId, 1));
        live.Single().ShouldBe((envelope.MessageId, 1));
        await Task.Delay(100, TestContext.Current.CancellationToken);
        checkInsOnly.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_retry_result_redelivers_after_the_delay_with_the_next_attempt_number()
    {
        var seen = new ConcurrentQueue<(Guid, int)>();
        _bus.Start("c", ["order.paid"], Recording(seen, attempt => attempt < 3 ? ConsumerResult.Retry(TimeSpan.FromSeconds(30)) : ConsumerResult.Ack));
        var envelope = Envelope();

        await _bus.PublishAsync(envelope, null, TestContext.Current.CancellationToken);
        await WaitForAsync(() => seen.Count == 1, "the first delivery");
        await Task.Delay(100, TestContext.Current.CancellationToken);
        seen.Count.ShouldBe(1);

        _clock.Advance(TimeSpan.FromSeconds(29));
        await Task.Delay(100, TestContext.Current.CancellationToken);
        seen.Count.ShouldBe(1);

        _clock.Advance(TimeSpan.FromSeconds(1));
        await WaitForAsync(() => seen.Count == 2, "the second delivery");
        // The bus registers the next delay only after the handler returns, which can come after the second delivery is seen:
        // advance the clock inside the wait, so a timer registered late still comes due.
        await WaitForAsync(() =>
        {
            _clock.Advance(TimeSpan.FromSeconds(30));
            return seen.Count == 3;
        }, "the third delivery");

        seen.Select(s => s.Item2).ShouldBe([1, 2, 3]);
        seen.Select(s => s.Item1).Distinct().ShouldHaveSingleItem().ShouldBe(envelope.MessageId);
    }

    [Fact]
    public async Task A_dead_result_is_not_delivered_again()
    {
        var seen = new ConcurrentQueue<(Guid, int)>();
        _bus.Start("c", ["order.paid"], Recording(seen, _ => ConsumerResult.Dead("x")));

        await _bus.PublishAsync(Envelope(), null, TestContext.Current.CancellationToken);
        await WaitForAsync(() => seen.Count == 1, "the delivery");
        _clock.Advance(TimeSpan.FromHours(1));
        await Task.Delay(150, TestContext.Current.CancellationToken);

        seen.Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_target_consumer_limits_delivery_to_that_consumer_alone()
    {
        var first = new ConcurrentQueue<(Guid, int)>();
        var second = new ConcurrentQueue<(Guid, int)>();
        _bus.Start("first", ["order.paid"], Recording(first));
        _bus.Start("second", ["order.paid"], Recording(second));
        var envelope = Envelope();

        await _bus.PublishAsync(envelope, "second", TestContext.Current.CancellationToken);

        await WaitForAsync(() => second.Count == 1, "the targeted consumer");
        await Task.Delay(100, TestContext.Current.CancellationToken);
        first.ShouldBeEmpty();
        second.Single().ShouldBe((envelope.MessageId, 1));
    }

    [Fact]
    public async Task Stop_leaves_the_delivery_in_flight_unacknowledged_and_drops_pending_redeliveries()
    {
        var inFlight = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        _bus.Start("blocking", ["order.paid"], async (_, _, ct) =>
        {
            Interlocked.Increment(ref calls);
            inFlight.TrySetResult(ct);
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return ConsumerResult.Ack;
        });
        var retries = new ConcurrentQueue<(Guid, int)>();
        _bus.Start("retrying", ["checkin.admitted"], Recording(retries, _ => ConsumerResult.Retry(TimeSpan.FromSeconds(10))));
        await _bus.PublishAsync(Envelope("checkin.admitted"), null, TestContext.Current.CancellationToken);
        await WaitForAsync(() => retries.Count == 1, "the retrying consumer's first delivery");
        await _bus.PublishAsync(Envelope(), null, TestContext.Current.CancellationToken);
        var token = await inFlight.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        _bus.Stop();

        token.IsCancellationRequested.ShouldBeTrue();
        _clock.Advance(TimeSpan.FromMinutes(1));
        await _bus.PublishAsync(Envelope(), null, TestContext.Current.CancellationToken);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        calls.ShouldBe(1);
        retries.Count.ShouldBe(1);
    }
}
