using System.Diagnostics;
using System.Net;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Acme.Ticketing.IntegrationTests.Live;
using Acme.Ticketing.IntegrationTests.Notifications;
using Npgsql;
using static Acme.Ticketing.IntegrationTests.Live.LiveTestSupport;

namespace Acme.Ticketing.IntegrationTests.Performance;

/// <summary>
/// SC-1206 (feature 012, T084), local only: the time from a committed change to the subscriber, with the change made on copy A and the
/// subscriber on copy B (RabbitMQ between the relay and the consumer, the Redis backplane between the copies). The clock starts when the
/// response of the paying or admitting call has been read (the change is committed by then) and stops when the subscriber's handler runs.
/// p95 must be within 3 seconds for paid orders and for admitted tickets. Run with <c>dotnet test --filter "Category=Performance"</c>.
/// </summary>
[Trait("Category", "Performance")]
public sealed class LiveLatencyTests : IAsyncLifetime
{
    private const int Warmup = 5;
    private const int Rounds = 80;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(3);

    private readonly List<IAsyncDisposable> _disposables = [];

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var disposable in _disposables)
        {
            await disposable.DisposeAsync();
        }

        NpgsqlConnection.ClearAllPools();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task A_paid_order_and_an_admitted_ticket_reach_a_subscriber_on_the_other_copy_within_three_seconds_at_p95()
    {
        var settings = LiveTestSupport.Settings(
            ("Messaging:Provider", "RabbitMq"),
            ("Messaging:RabbitMq:ConnectionString", await PostgresFixture.Current.EnsureRabbitMqAsync()),
            ("Live:Backplane:Provider", "Redis"),
            ("Live:Backplane:ConnectionString", PostgresFixture.Current.RedisConnectionString));
        var a = NewFactory(settings);
        var b = a.CreateCopy();
        _disposables.AddRange([a, b]);
        a.CreateClient().Dispose();
        b.CreateClient().Dispose();
        await a.ResetDatabaseAsync();
        using var scenario = new NotificationScenario(a);
        var (eventId, typeId) = await scenario.ArrangeLiveAsync(10_000);
        await using var subscriber = await ConnectAsync(b, TestTokens.OrganizerAdmin, user: "sub-b");
        var attendee = scenario.Attendee();

        var paid = new List<TimeSpan>();
        var admitted = new List<TimeSpan>();
        var admittedCount = 0;
        for (var i = 0; i < Warmup + Rounds; i++)
        {
            var orderId = await scenario.PlaceAsync(attendee, eventId, typeId, 1);
            var payResponse = await scenario.PayResponseAsync(attendee, orderId);
            payResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
            _ = await payResponse.Content.ReadAsStringAsync();
            var paidAt = DateTimeOffset.UtcNow;
            var order = (await subscriber.WaitForAsync("orders", where: m => m.Text("orderId") == orderId.ToString()))[0];

            var code = (await NotificationTestSupport.TicketCodesAsync(a, orderId))[0];
            var checkIn = await scenario.CheckInResponseAsync(eventId, code);
            checkIn.StatusCode.ShouldBe(HttpStatusCode.Created);
            _ = await checkIn.Content.ReadAsStringAsync();
            var checkedAt = DateTimeOffset.UtcNow;
            var expected = ++admittedCount;
            var admit = (await subscriber.WaitForAsync("check-ins", where: m => m.Payload.GetProperty("admitted").GetInt32() == expected))[0];

            if (i >= Warmup)
            {
                paid.Add(Latency(order.At - paidAt));
                admitted.Add(Latency(admit.At - checkedAt));
            }
        }

        var line = $"paid orders: p50 {Percentile(paid, 0.5).TotalMilliseconds:F0} ms, p95 {Percentile(paid, 0.95).TotalMilliseconds:F0} ms, max {paid.Max().TotalMilliseconds:F0} ms; "
            + $"admitted tickets: p50 {Percentile(admitted, 0.5).TotalMilliseconds:F0} ms, p95 {Percentile(admitted, 0.95).TotalMilliseconds:F0} ms, max {admitted.Max().TotalMilliseconds:F0} ms "
            + $"({Rounds} rounds each, outbox poll 100 ms, coalescing window 250 ms)";
        TestContext.Current.TestOutputHelper?.WriteLine(line);
        Percentile(paid, 0.95).ShouldBeLessThanOrEqualTo(Limit, line);
        Percentile(admitted, 0.95).ShouldBeLessThanOrEqualTo(Limit, line);
    }

    private static TimeSpan Latency(TimeSpan measured) => measured < TimeSpan.Zero ? TimeSpan.Zero : measured;

    private static TimeSpan Percentile(List<TimeSpan> samples, double fraction)
    {
        var sorted = samples.Order().ToList();
        return sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(sorted.Count * fraction) - 1)];
    }
}
