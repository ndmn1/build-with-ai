using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Acme.Ticketing.Application.Jobs;
using Acme.Ticketing.Domain.DomainEvents;
using Acme.Ticketing.Infrastructure.Jobs;
using Acme.Ticketing.Infrastructure.Messaging;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using static Acme.Ticketing.IntegrationTests.Infrastructure.OrderTestHelpers;

namespace Acme.Ticketing.IntegrationTests.Messaging;

/// <summary>A host with the event messaging on (Memory transport) and no relay, so recorded rows stay readable.</summary>
public sealed class RecordingMessagingFactory : ApiFactory
{
    public RecordingMessagingFactory()
        : base(new ApiFactoryOptions { MessagingMode = MessagingTestMode.Off, Settings = MessagingTestHelpers.MemorySettings(workers: false) })
    {
    }
}

/// <summary>
/// Story 1 scenarios 1 to 5 and 9 (FR-1201, FR-1202, FR-1210) through the real API: each of the seven business changes records exactly one
/// event of the matching type; a refused or repeated action records none; and the response of each action equals the one with the switch off.
/// </summary>
public sealed partial class EventRecordingTests(RecordingMessagingFactory factory) : CheckInTestBase(factory), IClassFixture<RecordingMessagingFactory>
{
    private async Task<IReadOnlyList<OutboxMessage>> RowsAsync(string? type = null) =>
        await MessagingTestHelpers.OutboxAsync(Factory.ConnectionString, type);

    [Fact]
    public async Task A_purchase_records_one_ticket_purchased_with_the_ticket_types_and_quantities()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();

        var order = await PlaceAsync(Attendee(), eventId, (typeId, 3));

        var row = (await RowsAsync()).ShouldHaveSingleItem();
        row.Type.ShouldBe(DomainEventTypes.TicketPurchased);
        row.TenantId.ShouldBe(TestData.OrganizerA);
        var data = JsonNode.Parse(row.Payload)!;
        data["orderId"]!.GetValue<Guid>().ShouldBe(order["id"]!.GetValue<Guid>());
        data["eventId"]!.GetValue<Guid>().ShouldBe(eventId);
        data["ticketTypes"]!.AsArray().Single()!["quantity"]!.GetValue<int>().ShouldBe(3);
        row.Payload.ShouldNotContain("ada@example.com");
        row.Payload.ShouldNotContain("Ada Attendee");
    }

    [Fact]
    public async Task A_payment_records_one_order_paid()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var attendee = Attendee();
        var orderId = (await PlaceAsync(attendee, eventId, (typeId, 2)))["id"]!.GetValue<Guid>();

        await PayAsync(attendee, orderId);

        (await RowsAsync(DomainEventTypes.OrderPaid)).ShouldHaveSingleItem();
        (await RowsAsync(DomainEventTypes.TicketPurchased)).ShouldHaveSingleItem();
        (await RowsAsync()).Count.ShouldBe(2);
    }

    [Fact]
    public async Task A_cancellation_records_one_order_cancelled()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var attendee = Attendee();
        var orderId = (await PlaceAsync(attendee, eventId, (typeId, 2)))["id"]!.GetValue<Guid>();

        (await attendee.PostAsync(CancelRoute(orderId), null, TestContext.Current.CancellationToken)).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await RowsAsync(DomainEventTypes.OrderCancelled)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_refund_records_one_order_refunded()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var attendee = Attendee();
        var orderId = (await PlaceAsync(attendee, eventId, (typeId, 2)))["id"]!.GetValue<Guid>();
        await PayAsync(attendee, orderId);

        await RefundAsync(orderId);

        (await RowsAsync(DomainEventTypes.OrderRefunded)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task The_expiry_job_records_one_order_expired_for_the_organizer_of_the_order()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var orderId = await OrderTestHelpers.InsertOrderAsync(
            Factory.ConnectionString,
            TestData.OrganizerA,
            eventId,
            "attendee-1",
            "awaiting_payment",
            [new LineSpec(typeId, 2)],
            holdExpiresAt: DateTimeOffset.UtcNow.AddMinutes(-5),
            placedAt: DateTimeOffset.UtcNow.AddMinutes(-20));

        await using (var scope = Factory.Services.CreateAsyncScope())
        {
            const string holder = "event-recording-test";
            (await scope.ServiceProvider.GetRequiredService<IJobLeaseStore>().TryAcquireAsync(JobsOptions.OrderExpiryName, holder, CancellationToken.None))
                .ShouldBeOfType<LeaseAcquisition.Acquired>();
            var run = new JobRun(Guid.CreateVersion7(), Guid.CreateVersion7().ToString("N"), JobsOptions.OrderExpiryName, holder, DateTimeOffset.UtcNow, 200, TimeSpan.FromSeconds(5));
            (await scope.ServiceProvider.GetRequiredService<ExpireOrdersJob>().RunAsync(run, CancellationToken.None)).Changed.ShouldBe(1);
        }

        var row = (await RowsAsync(DomainEventTypes.OrderExpired)).ShouldHaveSingleItem();
        row.TenantId.ShouldBe(TestData.OrganizerA);
        JsonNode.Parse(row.Payload)!["orderId"]!.GetValue<Guid>().ShouldBe(orderId);
    }

    [Fact]
    public async Task An_admitted_ticket_records_one_checkin_admitted()
    {
        var (eventId, typeId, ticket) = await ArrangeTicketAsync();

        await AdmitAsync(DoorStaff(), eventId, ticket.Code, "North door");

        var row = (await RowsAsync(DomainEventTypes.CheckInAdmitted)).ShouldHaveSingleItem();
        var data = JsonNode.Parse(row.Payload)!;
        data["ticketId"]!.GetValue<Guid>().ShouldBe(ticket.Id);
        data["ticketTypeId"]!.GetValue<Guid>().ShouldBe(typeId);
        row.Payload.ShouldNotContain(ticket.Code);
    }

    [Fact]
    public async Task An_event_update_and_a_ticket_type_update_each_record_one_event_changed()
    {
        var stored = await CreateEventAsync();
        var eventId = stored["id"]!.GetValue<Guid>();
        var typeId = await InsertTicketTypeAsync(eventId, quantity: 50, price: 10m);

        var updated = await Client.PutAsJsonAsync(
            $"/api/v1/events/{eventId}",
            new { title = "Renamed", description = stored["description"]?.GetValue<string>(), startsAt = stored["startsAt"]!.GetValue<string>(), endsAt = stored["endsAt"]!.GetValue<string>(), version = 1 },
            TestContext.Current.CancellationToken);
        updated.StatusCode.ShouldBe(HttpStatusCode.OK);
        var ticketType = await Client.PutAsJsonAsync(
            $"/api/v1/events/{eventId}/ticket-types/{typeId}",
            new { name = "General admission", description = (string?)null, price = 12m, currency = "EUR", quantity = 80, salesStartsAt = (DateTimeOffset?)null, salesEndsAt = (DateTimeOffset?)null, version = 1 },
            TestContext.Current.CancellationToken);
        ticketType.StatusCode.ShouldBe(HttpStatusCode.OK, await ticketType.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        var rows = await RowsAsync(DomainEventTypes.EventChanged);
        rows.Count.ShouldBe(2);
        JsonNode.Parse(rows[0].Payload)!["kinds"]!.AsArray().Select(k => k!.GetValue<string>()).ShouldBe(["title"]);
        JsonNode.Parse(rows[1].Payload)!["kinds"]!.AsArray().Select(k => k!.GetValue<string>()).ShouldBe(["price", "capacity"], ignoreOrder: true);
    }

    [Fact]
    public async Task Refused_stale_repeated_and_unchanged_actions_record_nothing()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync(quantity: 5);
        var attendee = Attendee();

        // Refused purchase: more tickets than exist.
        (await PostAsync(attendee, MyOrders, PlaceBody(eventId, (typeId, 50)))).IsSuccessStatusCode.ShouldBeFalse();
        (await RowsAsync()).ShouldBeEmpty();

        // The same Idempotency-Key repeated records the event once.
        var key = Guid.NewGuid().ToString();
        var first = await PostAsync(attendee, MyOrders, PlaceBody(eventId, (typeId, 1)), key);
        var repeat = await PostAsync(attendee, MyOrders, PlaceBody(eventId, (typeId, 1)), key);
        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        repeat.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await RowsAsync(DomainEventTypes.TicketPurchased)).ShouldHaveSingleItem();
        var orderId = JsonNode.Parse(await first.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!["data"]!["id"]!.GetValue<Guid>();

        // An action already in its target state: a second cancel.
        (await attendee.PostAsync(CancelRoute(orderId), null, TestContext.Current.CancellationToken)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await attendee.PostAsync(CancelRoute(orderId), null, TestContext.Current.CancellationToken)).IsSuccessStatusCode.ShouldBeFalse();
        (await RowsAsync(DomainEventTypes.OrderCancelled)).ShouldHaveSingleItem();

        // A stale update and an update that changes nothing.
        var stored = await CreateEventAsync();
        var id = stored["id"]!.GetValue<Guid>();
        var before = (await RowsAsync(DomainEventTypes.EventChanged)).Count;
        var body = new { title = stored["title"]!.GetValue<string>(), description = stored["description"]?.GetValue<string>(), startsAt = stored["startsAt"]!.GetValue<string>(), endsAt = stored["endsAt"]!.GetValue<string>(), version = 1 };
        (await Client.PutAsJsonAsync($"/api/v1/events/{id}", body with { version = 9 }, TestContext.Current.CancellationToken)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Client.PutAsJsonAsync($"/api/v1/events/{id}", body, TestContext.Current.CancellationToken)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await RowsAsync(DomainEventTypes.EventChanged)).Count.ShouldBe(before);

        // A refused scan records nothing.
        var (liveEvent, _, _) = await ArrangeTicketAsync();
        (await CheckInAsync(DoorStaff(), liveEvent, "NOT-A-TICKET-CODE")).IsSuccessStatusCode.ShouldBeFalse();
        (await RowsAsync(DomainEventTypes.CheckInAdmitted)).ShouldBeEmpty();
    }

    [Fact]
    public async Task The_response_status_headers_and_body_of_a_purchase_and_a_payment_equal_those_with_the_switch_off()
    {
        await using var off = Factory.CreateCopy(new Dictionary<string, string?> { ["Messaging:Enabled"] = "false" });
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var (eventIdOff, typeIdOff) = await ArrangeOnSaleAsync();
        using var attendeeOn = Factory.CreateClient(TestTokens.Attendee(1, TestData.OrganizerA));
        using var attendeeOff = off.CreateClient(TestTokens.Attendee(2, TestData.OrganizerA));

        var placedOn = await PostAsync(attendeeOn, MyOrders, PlaceBody(eventId, (typeId, 2)));
        var placedOff = await PostAsync(attendeeOff, MyOrders, PlaceBody(eventIdOff, (typeIdOff, 2)));
        var orderOn = JsonNode.Parse(await placedOn.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!["data"]!["id"]!.GetValue<Guid>();
        var orderOff = JsonNode.Parse(await placedOff.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!["data"]!["id"]!.GetValue<Guid>();
        var paidOn = await PostAsync(attendeeOn, PayRoute(orderOn), new { paymentToken = SuccessToken });
        var paidOff = await PostAsync(attendeeOff, PayRoute(orderOff), new { paymentToken = SuccessToken });

        await Same(placedOn, placedOff);
        await Same(paidOn, paidOff);
    }

    private static async Task Same(HttpResponseMessage on, HttpResponseMessage off)
    {
        on.StatusCode.ShouldBe(off.StatusCode);
        on.Headers.Select(h => h.Key).Order().ShouldBe(off.Headers.Select(h => h.Key).Order());
        Normalize(await on.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldBe(Normalize(await off.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)));
    }

    private static string Normalize(string json)
    {
        var text = GuidPattern().Replace(json, "<guid>");
        text = TimestampPattern().Replace(text, "<time>");
        return CodePattern().Replace(text, "\"code\":\"<code>\"");
    }

    [GeneratedRegex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")]
    private static partial Regex GuidPattern();

    [GeneratedRegex(@"\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(\.\d+)?(Z|[+-]\d\d:\d\d)")]
    private static partial Regex TimestampPattern();

    [GeneratedRegex("\"code\":\"[^\"]*\"")]
    private static partial Regex CodePattern();
}
