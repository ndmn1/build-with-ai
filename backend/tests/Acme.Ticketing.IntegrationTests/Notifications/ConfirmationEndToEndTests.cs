using System.Net;
using System.Text.Json.Nodes;
using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Application.Notifications;
using Acme.Ticketing.Domain.Notifications;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Acme.Ticketing.IntegrationTests.Messaging;
using Microsoft.Extensions.DependencyInjection;

namespace Acme.Ticketing.IntegrationTests.Notifications;

/// <summary>
/// T061, Story 2 scenarios 1 to 3, 6, 7, 9 and 10 and Story 4 scenario 1, through the real API, the Memory transport, the consumer, the dispatcher
/// and the Mailpit container: a paid order sends one confirmation to the buyer and one alert to each subscribed user of that organizer, once.
/// </summary>
public sealed class ConfirmationEndToEndTests(NotificationsFactory factory) : IntegrationTestBase(factory), IClassFixture<NotificationsFactory>
{
    private const string Admin1 = "admin1@example.test";
    private const string Ops2 = "ops2@example.test";
    private const string Quiet3 = "quiet3@example.test";
    private const string OtherOrganizerAdmin = "b-admin@example.test";

    private readonly MailpitClient _mailpit = new(PostgresFixture.Current.MailpitApiUrl);

    public override ValueTask DisposeAsync()
    {
        _mailpit.Dispose();
        return base.DisposeAsync();
    }

    private async Task ArrangeAlertsAsync()
    {
        await NotificationTestSupport.SaveSettingsAsync(Factory, TestData.OrganizerA);
        await NotificationTestSupport.SaveSettingsAsync(Factory, TestData.OrganizerB);
        await NotificationTestSupport.SaveAlertAsync(Factory, TestData.OrganizerA, "admin-1", Admin1, AlertKind.OrderPaid);
        await NotificationTestSupport.SaveAlertAsync(Factory, TestData.OrganizerA, "ops-2", Ops2, AlertKind.OrderPaid);
        await NotificationTestSupport.SaveAlertAsync(Factory, TestData.OrganizerA, "quiet-3", Quiet3, AlertKind.EventChanged);
        await NotificationTestSupport.SaveAlertAsync(Factory, TestData.OrganizerB, "b-admin", OtherOrganizerAdmin, AlertKind.OrderPaid);
    }

    /// <summary>Waits until at least <paramref name="expected"/> rows exist, every one of them has reached a final status and the outbox is drained.</summary>
    private async Task<IReadOnlyList<Acme.Ticketing.Infrastructure.Notifications.NotificationMessageRow>> SettledRowsAsync(int expected)
    {
        IReadOnlyList<Acme.Ticketing.Infrastructure.Notifications.NotificationMessageRow> rows = [];
        await MessagingTestHelpers.WaitUntilAsync(
            async () =>
            {
                rows = await NotificationTestSupport.RowsAsync(Factory);
                return rows.Count >= expected && rows.All(r => r.Status is "sent" or "skipped" or "failed");
            },
            $"{expected} notification rows to settle");
        await Factory.WaitUntilOutboxDrainedAsync();
        return rows;
    }

    private async Task<Guid> PlaceAndPayAsync(NotificationScenario scenario, int quantity = 2, int available = 100)
    {
        var (eventId, typeId) = await scenario.ArrangeOnSaleAsync(available, title: "Spring Concert");
        var attendee = scenario.Attendee();
        var orderId = await scenario.PlaceAsync(attendee, eventId, typeId, quantity);
        await scenario.PayAsync(attendee, orderId);
        return orderId;
    }

    [Fact]
    public async Task A_paid_order_sends_one_confirmation_to_the_buyer_and_one_alert_to_each_subscribed_user_of_that_organizer()
    {
        await ArrangeAlertsAsync();
        using var scenario = new NotificationScenario(Factory);

        var orderId = await PlaceAndPayAsync(scenario);

        var rows = await SettledRowsAsync(expected: 4);
        rows.Count(r => r.Status == "sent").ShouldBe(3);
        await _mailpit.WaitForAsync(3, cancellationToken: TestContext.Current.CancellationToken);
        var all = await _mailpit.ListAsync(cancellationToken: TestContext.Current.CancellationToken);
        all.Count.ShouldBe(3);
        var confirmation = (await _mailpit.ListAsync(NotificationTestSupport.BuyerEmail, TestContext.Current.CancellationToken)).ShouldHaveSingleItem();
        var read = await _mailpit.ReadAsync(confirmation.Id, TestContext.Current.CancellationToken);
        read.Subject.ShouldContain("Spring Concert");
        read.Text.ShouldContain("Spring Concert");
        read.Text.ShouldContain(orderId.ToString()[..8]);
        foreach (var code in await NotificationTestSupport.TicketCodesAsync(Factory, orderId))
        {
            read.Text.ShouldContain(code, customMessage: "the ticket code is in the attendee's own confirmation");
        }

        (await _mailpit.CountAsync(Admin1, TestContext.Current.CancellationToken)).ShouldBe(1);
        (await _mailpit.CountAsync(Ops2, TestContext.Current.CancellationToken)).ShouldBe(1);
        (await _mailpit.CountAsync(Quiet3, TestContext.Current.CancellationToken)).ShouldBe(0);
        (await _mailpit.CountAsync(OtherOrganizerAdmin, TestContext.Current.CancellationToken)).ShouldBe(0);
        rows.Single(r => r.Channel == "sms").Reason.ShouldBe(ReasonCodes.ChannelOff);
        rows.ShouldAllBe(r => r.TenantId == TestData.OrganizerA);
        rows.ShouldAllBe(r => r.ToAddress == null);
    }

    [Fact]
    public async Task Processing_the_same_event_twice_sends_one_message()
    {
        await ArrangeAlertsAsync();
        using var scenario = new NotificationScenario(Factory);
        using var deliveries = new MeterCollector(Factory.Services.GetRequiredService<MessagingTelemetry>().Meter);
        await PlaceAndPayAsync(scenario);
        await SettledRowsAsync(expected: 4);
        await _mailpit.WaitForAsync(3, cancellationToken: TestContext.Current.CancellationToken);
        var paid = (await MessagingTestHelpers.OutboxAsync(Factory.ConnectionString, "order.paid")).Single();
        var envelope = new MessageEnvelope(
            paid.Id, paid.CorrelationId, paid.Type, paid.Version, paid.OccurredAt, paid.TenantId, EnvelopeSerializer.ReadData(paid.Type, paid.Version, paid.Payload));

        await Factory.Services.GetRequiredService<IMessagePublisher>().PublishAsync(envelope, null, TestContext.Current.CancellationToken);

        await MessagingTestHelpers.WaitUntilAsync(() => Task.FromResult(deliveries.Value("messaging.consumer.deliveries", "outcome=duplicate") >= 1), "the repeated delivery to be recognized");
        (await NotificationTestSupport.RowsAsync(Factory)).Count.ShouldBe(4);
        (await _mailpit.CountAsync(cancellationToken: TestContext.Current.CancellationToken)).ShouldBe(3);
    }

    [Fact]
    public async Task A_channel_the_organizer_has_not_enabled_sends_nothing_and_the_skip_is_stored_and_counted()
    {
        await NotificationTestSupport.SaveSettingsAsync(Factory, TestData.OrganizerA, attendeeEmail: false);
        using var scenario = new NotificationScenario(Factory);
        using var counters = new MeterCollector(Factory.Services.GetRequiredService<NotificationTelemetry>().Meter);

        await PlaceAndPayAsync(scenario);

        var rows = await SettledRowsAsync(expected: 2);
        rows.ShouldAllBe(r => r.Status == "skipped" && r.Reason == ReasonCodes.ChannelOff);
        counters.Value("notifications.messages", "reason=channel-off").ShouldBeGreaterThanOrEqualTo(2);
        (await _mailpit.CountAsync(cancellationToken: TestContext.Current.CancellationToken)).ShouldBe(0);
    }

    [Fact]
    public async Task An_organizer_with_notifications_off_sends_nothing()
    {
        await NotificationTestSupport.SaveSettingsAsync(Factory, TestData.OrganizerA, enabled: false);
        await NotificationTestSupport.SaveAlertAsync(Factory, TestData.OrganizerA, "admin-1", Admin1, AlertKind.OrderPaid);
        using var scenario = new NotificationScenario(Factory);

        await PlaceAndPayAsync(scenario);

        var rows = await SettledRowsAsync(expected: 1);
        rows.ShouldAllBe(r => r.Status == "skipped" && r.Reason == ReasonCodes.NotificationsOff);
        (await _mailpit.CountAsync(cancellationToken: TestContext.Current.CancellationToken)).ShouldBe(0);
    }

    [Fact]
    public async Task A_buyer_without_an_email_gets_no_confirmation_and_the_skip_is_stored()
    {
        await NotificationTestSupport.SaveSettingsAsync(Factory, TestData.OrganizerA);
        using var scenario = new NotificationScenario(Factory);
        var (eventId, typeId) = await scenario.ArrangeOnSaleAsync();
        var orderId = await OrderTestHelpers.InsertOrderAsync(
            Factory.ConnectionString, TestData.OrganizerA, eventId, "attendee-1", "paid", [new OrderTestHelpers.LineSpec(typeId, 1)], tickets: true, buyerEmail: string.Empty);

        await OutboxRows.InsertAsync(Factory.ConnectionString, TestData.OrganizerA, "order.paid", payload: $$"""{"orderId":"{{orderId}}","eventId":"{{eventId}}","ticketTypes":[{"ticketTypeId":"{{typeId}}","quantity":1}]}""");

        var rows = await SettledRowsAsync(expected: 2);
        rows.Single(r => r.Channel == "email").Reason.ShouldBe(ReasonCodes.NoContact);
        (await _mailpit.CountAsync(cancellationToken: TestContext.Current.CancellationToken)).ShouldBe(0);
    }

    [Fact]
    public async Task A_suspended_organizer_sends_nothing_and_the_event_is_counted_as_skipped()
    {
        await NotificationTestSupport.SaveSettingsAsync(Factory, TestData.OrganizerA);
        using var scenario = new NotificationScenario(Factory);
        var (eventId, typeId) = await scenario.ArrangeOnSaleAsync();
        var orderId = await OrderTestHelpers.InsertOrderAsync(
            Factory.ConnectionString, TestData.OrganizerA, eventId, "attendee-1", "paid", [new OrderTestHelpers.LineSpec(typeId, 1)], tickets: true);
        await TestData.SetOrganizerStatusAsync(Factory.ConnectionString, TestData.OrganizerA, "Suspended");
        using var deliveries = new MeterCollector(Factory.Services.GetRequiredService<MessagingTelemetry>().Meter);

        await OutboxRows.InsertAsync(Factory.ConnectionString, TestData.OrganizerA, "order.paid", payload: $$"""{"orderId":"{{orderId}}","eventId":"{{eventId}}","ticketTypes":[]}""");

        await MessagingTestHelpers.WaitUntilAsync(() => Task.FromResult(deliveries.Value("messaging.consumer.deliveries", "outcome=skipped") >= 1), "the suspended organizer's event to be skipped");
        await Factory.WaitUntilOutboxDrainedAsync();
        (await NotificationTestSupport.RowsAsync(Factory)).ShouldBeEmpty();
        (await _mailpit.CountAsync(cancellationToken: TestContext.Current.CancellationToken)).ShouldBe(0);
    }

    [Fact]
    public async Task The_sold_out_alert_goes_once()
    {
        await NotificationTestSupport.SaveSettingsAsync(Factory, TestData.OrganizerA);
        await NotificationTestSupport.SaveAlertAsync(Factory, TestData.OrganizerA, "admin-1", Admin1, AlertKind.OrderPaid, AlertKind.SoldOut);
        using var scenario = new NotificationScenario(Factory);

        await PlaceAndPayAsync(scenario, quantity: 2, available: 2);

        var rows = await SettledRowsAsync(expected: 4);
        rows.Count(r => r.Kind == "alert-sold-out" && r.Status == "sent").ShouldBe(1);
        rows.Count(r => r.Kind == "alert-order-paid" && r.Status == "sent").ShouldBe(1);
        (await _mailpit.WaitForAsync(3, cancellationToken: TestContext.Current.CancellationToken)).Count.ShouldBe(3);
        (await _mailpit.CountAsync(Admin1, TestContext.Current.CancellationToken)).ShouldBe(2);
    }

    [Fact]
    public async Task The_purchase_and_payment_responses_equal_those_with_notifications_off()
    {
        JsonNode place;
        JsonNode pay;
        await using (var baseline = NotificationTestSupport.NewFactory(new Dictionary<string, string?>()))
        {
            baseline.CreateClient().Dispose();
            await baseline.ResetDatabaseAsync();
            using var offScenario = new NotificationScenario(baseline);
            (place, pay) = await PurchaseResponsesAsync(offScenario);
        }

        await Factory.ResetDatabaseAsync();
        await NotificationTestSupport.SaveSettingsAsync(Factory, TestData.OrganizerA);
        using var onScenario = new NotificationScenario(Factory);
        var (placeOn, payOn) = await PurchaseResponsesAsync(onScenario);

        Shape(placeOn).ShouldBe(Shape(place));
        Shape(payOn).ShouldBe(Shape(pay));
    }

    private static async Task<(JsonNode Place, JsonNode Pay)> PurchaseResponsesAsync(NotificationScenario scenario)
    {
        var (eventId, typeId) = await scenario.ArrangeOnSaleAsync();
        var attendee = scenario.Attendee();
        var place = await scenario.PlaceResponseAsync(attendee, eventId, typeId, 2);
        place.StatusCode.ShouldBe(HttpStatusCode.Created);
        var placed = await NotificationScenario.Read(place);
        var pay = await scenario.PayResponseAsync(attendee, placed["data"]!["id"]!.GetValue<Guid>());
        pay.StatusCode.ShouldBe(HttpStatusCode.OK);
        return (placed, await NotificationScenario.Read(pay));
    }

    /// <summary>The names and kinds of every JSON property, so two responses are equal when only their values (ids, times, codes) differ.</summary>
    private static string Shape(JsonNode? node, string path = "$") => node switch
    {
        JsonObject o => string.Join(';', o.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => Shape(p.Value, $"{path}.{p.Key}"))),
        JsonArray a => $"{path}[{a.Count}]" + string.Join(';', a.Select((item, i) => Shape(item, $"{path}[{i}]"))),
        null => $"{path}:null",
        _ => $"{path}:{node.GetValueKind()}",
    };
}
