using System.Net;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Orders;

/// <summary>contracts/my-orders-api.md "Get": US1-6, US4-2, US4-3 (T025, T084).</summary>
public sealed class GetMyOrderTests(ApiFactory factory) : OrderTestBase(factory)
{
    [Fact]
    public async Task An_order_is_returned_with_every_field_and_no_organizer()
    {
        var (eventId, ticketTypeId) = await ArrangeOnSaleAsync();
        var attendee = Attendee();
        var placed = await PlaceAsync(attendee, eventId, (ticketTypeId, 2));

        var response = await attendee.GetAsync(MyOrder(placed["id"]!.GetValue<Guid>()));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var text = await response.Content.ReadAsStringAsync();
        text.ShouldNotContain("tenant", Case.Insensitive);
        var order = (await ReadJsonAsync(response))["data"]!;
        order.AsObject().Select(p => p.Key).ShouldBe(
            ["id", "eventId", "eventTitle", "status", "currency", "total", "ticketCount", "buyerName", "buyerEmail", "placedAt",
             "holdExpiresAt", "paidAt", "cancelledAt", "expiredAt", "refundedAt", "lines", "payment", "declinedPaymentCount",
             "tickets", "version", "createdAt", "updatedAt"],
            ignoreOrder: true);
        order["buyerName"]!.GetValue<string>().ShouldBe("Ada Attendee");
        order["buyerEmail"]!.GetValue<string>().ShouldBe("ada@example.com");
        order["version"]!.GetValue<long>().ShouldBe(1);
        order["declinedPaymentCount"]!.GetValue<int>().ShouldBe(0);
        order.ToJsonString().ShouldBe(placed.ToJsonString());
    }

    [Fact]
    public async Task Us1_6_an_order_whose_hold_ended_shows_expired_and_its_stored_status_is_unchanged()
    {
        var (eventId, ticketTypeId) = await ArrangeOnSaleAsync(quantity: 10);
        var orderId = await OrderTestHelpers.InsertOrderAsync(
            Factory.ConnectionString,
            TestData.OrganizerA,
            eventId,
            "attendee-1",
            "awaiting_payment",
            [new OrderTestHelpers.LineSpec(ticketTypeId, 4)],
            holdExpiresAt: DateTimeOffset.UtcNow.AddMinutes(-1),
            placedAt: DateTimeOffset.UtcNow.AddMinutes(-16));

        var response = await Attendee().GetAsync(MyOrder(orderId));

        (await ReadJsonAsync(response))["data"]!["status"]!.GetValue<string>().ShouldBe("expired");
        (await OrderTestHelpers.ScalarAsync<string>(Factory.ConnectionString, "SELECT status FROM orders WHERE id = @id", orderId)).ShouldBe("awaiting_payment");
        (await AvailableAsync(eventId, ticketTypeId)).ShouldBe(10);
        (await TestData.ReadAuditRecordsAsync(Factory.ConnectionString, orderId)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Us4_2_a_paid_order_shows_its_lines_totals_and_every_ticket_with_its_code()
    {
        var eventId = await InsertEventAsync();
        var general = await InsertTicketTypeAsync(eventId, name: "General admission", price: 25.00m);
        var vip = await InsertTicketTypeAsync(eventId, name: "VIP", price: 80.00m);
        var attendee = Attendee();
        var placed = await PlaceAsync(attendee, eventId, (general, 2), (vip, 1));
        var orderId = placed["id"]!.GetValue<Guid>();
        await PayAsync(attendee, orderId);

        var order = (await ReadJsonAsync(await attendee.GetAsync(MyOrder(orderId))))["data"]!;

        order["status"]!.GetValue<string>().ShouldBe("paid");
        NumberText(order["total"]!).ShouldBe("130.00");
        var lines = order["lines"]!.AsArray();
        lines.Count.ShouldBe(2);
        lines.ShouldContain(l => l!["ticketTypeName"]!.GetValue<string>() == "General admission" && l["quantity"]!.GetValue<int>() == 2 && NumberText(l["lineTotal"]!) == "50.00");
        lines.ShouldContain(l => l!["ticketTypeName"]!.GetValue<string>() == "VIP" && NumberText(l["unitPrice"]!) == "80.00" && NumberText(l["lineTotal"]!) == "80.00");
        var tickets = order["tickets"]!.AsArray();
        tickets.Count.ShouldBe(3);
        tickets.Count(t => t!["ticketTypeId"]!.GetValue<Guid>() == general).ShouldBe(2);
        tickets.Count(t => t!["ticketTypeId"]!.GetValue<Guid>() == vip).ShouldBe(1);
        tickets.Select(t => t!["code"]!.GetValue<string>()).Distinct().Count().ShouldBe(3);
        order["payment"]!["outcome"]!.GetValue<string>().ShouldBe("succeeded");
        NumberText(order["payment"]!["amount"]!).ShouldBe("130.00");
    }

    [Fact]
    public async Task A_refunded_orders_tickets_are_all_void()
    {
        var (eventId, ticketTypeId) = await ArrangeOnSaleAsync();
        var orderId = await OrderTestHelpers.InsertOrderAsync(
            Factory.ConnectionString, TestData.OrganizerA, eventId, "attendee-1", "refunded", [new OrderTestHelpers.LineSpec(ticketTypeId, 2)], tickets: true);

        var order = (await ReadJsonAsync(await Attendee().GetAsync(MyOrder(orderId))))["data"]!;

        order["status"]!.GetValue<string>().ShouldBe("refunded");
        order["tickets"]!.AsArray().Count.ShouldBe(2);
        order["tickets"]!.AsArray().ShouldAllBe(t => t!["status"]!.GetValue<string>() == "void");
    }

    [Fact]
    public async Task A_line_whose_ticket_type_was_deleted_keeps_its_name_and_price_without_the_reference()
    {
        var eventId = await InsertEventAsync();
        var orderId = await OrderTestHelpers.InsertOrderAsync(
            Factory.ConnectionString, TestData.OrganizerA, eventId, "attendee-1", "cancelled", [new OrderTestHelpers.LineSpec(null, 1, 12.50m, "Gone")]);

        var line = (await ReadJsonAsync(await Attendee().GetAsync(MyOrder(orderId))))["data"]!["lines"]!.AsArray().Single()!;

        line["ticketTypeId"].ShouldBeNull();
        line["ticketTypeName"]!.GetValue<string>().ShouldBe("Gone");
        NumberText(line["unitPrice"]!).ShouldBe("12.50");
    }

    [Fact]
    public async Task Us4_3_another_attendees_another_organizers_unknown_and_malformed_orders_are_not_found()
    {
        var (eventId, ticketTypeId) = await ArrangeOnSaleAsync();
        var placed = await PlaceAsync(Attendee(1), eventId, (ticketTypeId, 1));
        var orderId = placed["id"]!.GetValue<Guid>();

        (await Attendee(2).GetAsync(MyOrder(orderId))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Attendee(1, TestData.OrganizerB).GetAsync(MyOrder(orderId))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Attendee(1).GetAsync(MyOrder(Guid.CreateVersion7()))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Attendee(1).GetAsync($"{MyOrders}/not-a-guid")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
