using System.Diagnostics;
using Acme.Ticketing.Api.Live;
using Acme.Ticketing.Application.Live;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using static Acme.Ticketing.IntegrationTests.Live.LiveTestSupport;

namespace Acme.Ticketing.IntegrationTests.Live;

/// <summary>
/// T081, FR-1228, FR-1229 and research R132: connection limits per user and per organizer, a stalled subscriber that is dropped without
/// delaying anyone, and the rate of updates to one subscriber.
/// </summary>
public sealed class LiveLimitsTests : IAsyncLifetime
{
    private readonly ApiFactory _factory = NewFactory(Settings(
        ("Live:MaxConnectionsPerUser", "2"),
        ("Live:MaxConnectionsPerOrganizer", "3"),
        ("Live:BufferBytes", "4096"),
        ("Live:SendTimeoutMilliseconds", "300")));

    private readonly LiveCounters _counters = new();

    public async ValueTask InitializeAsync()
    {
        _ = _factory.CreateClient();
        await _factory.ResetDatabaseAsync();
    }

    public ValueTask DisposeAsync()
    {
        _counters.Dispose();
        _factory.Dispose();
        return ValueTask.CompletedTask;
    }

    private static async Task<LiveClient> TryConnectAsync(ApiFactory factory, string user)
    {
        var client = LiveClient.For(factory, Token(TestTokens.OrganizerAdmin, user: user));
        try
        {
            await client.ConnectAsync();
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException)
        {
            // Refused connections may already be closed when the start call returns.
        }

        return client;
    }

    [Fact]
    public async Task A_connection_over_the_per_user_limit_is_aborted_right_after_connect_and_counted()
    {
        await using var first = await ConnectAsync(_factory, TestTokens.OrganizerAdmin, user: "u1");
        await using var second = await ConnectAsync(_factory, TestTokens.OrganizerAdmin, user: "u1");

        await using var third = await TryConnectAsync(_factory, "u1");
        await third.Closed.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        _counters.Sum("live.subscribers.refused", "reason=user-limit").ShouldBe(1);
        third.Of("connected").ShouldBeEmpty();
        first.State.ToString().ShouldBe("Connected");
        _factory.Services.GetRequiredService<LiveConnectionTracker>().Count.ShouldBe(2);

        // Another user of the same organizer is not affected by u1's limit.
        await using var other = await ConnectAsync(_factory, TestTokens.OrganizerAdmin, user: "u2");
        other.Of("connected").Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_connection_over_the_per_organizer_limit_is_aborted_and_counted_while_another_organizer_is_not_affected()
    {
        await using var a1 = await ConnectAsync(_factory, TestTokens.OrganizerAdmin, user: "u1");
        await using var a2 = await ConnectAsync(_factory, TestTokens.OrganizerAdmin, user: "u1");
        await using var a3 = await ConnectAsync(_factory, TestTokens.OrganizerAdmin, user: "u2");

        await using var refused = await TryConnectAsync(_factory, "u3");
        await refused.Closed.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        _counters.Sum("live.subscribers.refused", "reason=organizer-limit").ShouldBe(1);
        await using var b = await ConnectAsync(_factory, TestTokens.OrganizerAdmin, TestData.OrganizerB, "b1");
        b.Of("connected").Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_closed_connection_gives_its_place_back()
    {
        await using var first = await ConnectAsync(_factory, TestTokens.OrganizerAdmin, user: "u1");
        await using var second = await ConnectAsync(_factory, TestTokens.OrganizerAdmin, user: "u1");
        await second.StopAsync();
        await MessagingTestHelpers.WaitUntilAsync(
            () => Task.FromResult(_factory.Services.GetRequiredService<LiveConnectionTracker>().Count == 1), "the tracker to forget the connection");

        await using var again = await ConnectAsync(_factory, TestTokens.OrganizerAdmin, user: "u1");

        again.Of("connected").Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_stalled_subscriber_is_dropped_after_the_send_timeout_and_neither_another_subscriber_nor_a_payment_waits_for_it()
    {
        using var scenario = Scenario(_factory);
        var (eventId, typeId) = await scenario.ArrangeOnSaleAsync(100);
        await using var fast = await ConnectAsync(_factory, TestTokens.OrganizerAdmin, user: "fast");
        using var stalled = await StalledLiveClient.ConnectAsync(_factory, Token(TestTokens.OrganizerAdmin, user: "stalled"));
        var tracker = _factory.Services.GetRequiredService<LiveConnectionTracker>();
        await MessagingTestHelpers.WaitUntilAsync(() => Task.FromResult(tracker.Count == 2), "both subscribers to be known");
        var coalescer = _factory.Services.GetRequiredService<LiveCoalescer>();

        // Fill what the stalled subscriber's output can hold: the first update is taken, a later one waits on it and times out.
        var fat = new string('x', 3000);
        var submitted = Stopwatch.StartNew();
        for (var i = 0; i < 6; i++)
        {
            coalescer.Submit(new LiveUpdate(
                TestData.OrganizerA, LiveKinds.CheckIns, Guid.NewGuid(), null, new { eventId, asOf = DateTimeOffset.UtcNow, admitted = i, filler = fat }));
        }

        // The healthy subscriber has its updates within the coalescing window and long before any send timeout.
        (await fast.WaitForAsync("check-ins", 6)).ShouldNotBeEmpty();
        submitted.Elapsed.ShouldBeLessThan(TimeSpan.FromMilliseconds(1000));
        await MessagingTestHelpers.WaitUntilAsync(() => Task.FromResult(_counters.Sum("live.updates.dropped", "reason=timeout") >= 1), "a send to time out");

        // The stalled connection is dropped, the other stays, and a resync follows once sending works again.
        await MessagingTestHelpers.WaitUntilAsync(() => Task.FromResult(tracker.Count == 1), "the stalled subscriber to be dropped");
        (await fast.WaitForAsync("resync", 1)).ShouldNotBeEmpty();
        _counters.Sum("live.updates.dropped", "reason=timeout").ShouldBeGreaterThanOrEqualTo(1);
        fast.State.ToString().ShouldBe("Connected");

        // A payment is never delayed by any of this.
        var attendee = scenario.Attendee();
        var payment = Stopwatch.StartNew();
        var orderId = await scenario.PlaceAsync(attendee, eventId, typeId, 1);
        await scenario.PayAsync(attendee, orderId);
        payment.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(2));
        (await fast.WaitForAsync("orders", where: m => m.Text("change") == "paid")).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task Updates_to_one_subscriber_stay_within_the_rate_limit_and_end_with_the_newest()
    {
        await using var client = await ConnectAsync(_factory, TestTokens.OrganizerAdmin, user: "rate");
        var coalescer = _factory.Services.GetRequiredService<LiveCoalescer>();
        var eventId = Guid.NewGuid();

        var started = Stopwatch.StartNew();
        var admitted = 0;
        while (started.ElapsedMilliseconds < 900)
        {
            coalescer.Submit(Update(TestData.OrganizerA, LiveKinds.CheckIns, ++admitted, eventId));
            await Task.Delay(15, TestContext.Current.CancellationToken);
        }

        var last = admitted;
        await client.WaitForAsync("check-ins", where: m => m.Payload.GetProperty("admitted").GetInt32() == last);

        var received = client.Of("check-ins");
        received.Count.ShouldBeGreaterThan(0);
        received.Count.ShouldBeLessThanOrEqualTo(6, "4 updates per second over about a second, plus the last one");
        admitted.ShouldBeGreaterThan(40);
        _counters.Sum("live.updates.coalesced").ShouldBeGreaterThan(30);
    }
}
