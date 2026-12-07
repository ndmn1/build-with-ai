using System.Net;
using Acme.Ticketing.Application.Live;
using Acme.Ticketing.Application.Notifications;
using Acme.Ticketing.Domain.Notifications;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Acme.Ticketing.IntegrationTests.Notifications;
using Microsoft.Extensions.DependencyInjection;
using static Acme.Ticketing.IntegrationTests.Live.LiveTestSupport;

namespace Acme.Ticketing.IntegrationTests.Live;

/// <summary>
/// T082, Story 3 scenario 7 and SC-1206 with two copies of the service on one database, one RabbitMQ queue per consumer and the Redis
/// container: a change handled on one copy reaches a subscriber on the other; each event has one live-update step and one confirmation;
/// with no backplane an update reaches the local copy only, and the start log says so.
/// </summary>
public sealed class LiveBackplaneTests : IAsyncLifetime
{
    private readonly List<ApiFactory> _factories = [];

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var factory in _factories)
        {
            await factory.DisposeAsync();
        }
    }

    private async Task<(ApiFactory A, ApiFactory B)> StartCopiesAsync(bool redis)
    {
        var settings = NotificationTestSupport.Settings();
        settings["Live:Enabled"] = "true";
        settings["Live:SendTimeoutMilliseconds"] = "1000";
        if (redis)
        {
            settings["Messaging:Provider"] = "RabbitMq";
            settings["Messaging:RabbitMq:ConnectionString"] = await PostgresFixture.Current.EnsureRabbitMqAsync();
            settings["Live:Backplane:Provider"] = "Redis";
            settings["Live:Backplane:ConnectionString"] = PostgresFixture.Current.RedisConnectionString;
        }
        else
        {
            settings["Live:Backplane:Provider"] = "None";
        }

        var a = NotificationTestSupport.NewFactory(settings);
        var b = a.CreateCopy();
        _factories.AddRange([a, b]);
        a.CreateClient().Dispose();
        b.CreateClient().Dispose();
        await a.ResetDatabaseAsync();
        return (a, b);
    }

    [Fact]
    public async Task An_order_paid_on_copy_A_reaches_a_subscriber_on_copy_B_and_is_produced_and_confirmed_once()
    {
        var (a, b) = await StartCopiesAsync(redis: true);
        using var scenario = Scenario(a);
        using var mailpit = new MailpitClient(PostgresFixture.Current.MailpitApiUrl);
        await NotificationTestSupport.SaveSettingsAsync(a, TestData.OrganizerA);
        var (eventId, typeId) = await scenario.ArrangeOnSaleAsync(100);
        await using var onA = await ConnectAsync(a, TestTokens.OrganizerAdmin, user: "sub-a");
        await using var onB = await ConnectAsync(b, TestTokens.OrganizerAdmin, user: "sub-b");

        var attendee = scenario.Attendee();
        var orderId = await scenario.PlaceAsync(attendee, eventId, typeId, 2);
        await scenario.PayAsync(attendee, orderId);

        foreach (var client in new[] { onA, onB })
        {
            (await client.WaitForAsync("availability", where: m => m.Payload.GetProperty("ticketTypes")[0].GetProperty("sold").GetInt32() == 2)).ShouldNotBeEmpty();
            (await client.WaitForAsync("orders", where: m => m.Text("change") == "paid" && m.Payload.GetProperty("orderId").GetGuid() == orderId)).ShouldNotBeEmpty();
        }

        // One live-update step per event, wherever it ran, and one confirmation.
        await a.WaitUntilOutboxDrainedAsync();
        await MessagingTestHelpers.WaitUntilAsync(
            async () => (await MessagingTestHelpers.NotificationsAsync(a.ConnectionString)).Count(r => r.Kind == NotificationKinds.OrderPaid && r.Channel == ChannelRules.Email && r.Status == "sent") == 1,
            "the confirmation to be sent");
        await mailpit.WaitForAsync(1, NotificationTestSupport.BuyerEmail);
        var outbox = await MessagingTestHelpers.OutboxAsync(a.ConnectionString);
        var live = await MessagingTestHelpers.ConsumedAsync(a.ConnectionString, "live-updates");
        // The database is shared with other tests, so rows left by them may be present: every outbox event of this
        // run has exactly one live-updates step, and no step is recorded twice.
        var liveIds = live.Select(c => c.MessageId).ToList();
        liveIds.Distinct().Count().ShouldBe(liveIds.Count, "no live-updates step runs twice");
        outbox.Select(o => o.Id).Except(liveIds).ShouldBeEmpty("each event has a live-updates step");
        (await mailpit.ListAsync(NotificationTestSupport.BuyerEmail)).Count.ShouldBe(1);
        (await MessagingTestHelpers.NotificationsAsync(a.ConnectionString)).Count(r => r.Kind == NotificationKinds.OrderPaid && r.Channel == ChannelRules.Email).ShouldBe(1);
    }

    [Fact]
    public async Task With_no_backplane_an_update_reaches_the_local_copy_only_and_the_start_log_says_so()
    {
        var (a, b) = await StartCopiesAsync(redis: false);
        await using var onA = await ConnectAsync(a, TestTokens.OrganizerAdmin, user: "sub-a");
        await using var onB = await ConnectAsync(b, TestTokens.OrganizerAdmin, user: "sub-b");

        (await a.Services.GetRequiredService<ILiveSender>().SendAsync(Update(TestData.OrganizerA, LiveKinds.CheckIns, 7), CancellationToken.None)).ShouldBe(LiveSendResult.Sent);
        await BarrierAsync(b, TestData.OrganizerA, onB);

        (await onA.WaitForAsync("check-ins")).ShouldNotBeEmpty();
        onB.Of("check-ins").ShouldBeEmpty();
        await a.Logs.WaitForAsync(events => events.Any(e => e.RenderMessage(null).Contains("Backplane None", StringComparison.Ordinal)));
    }
}
