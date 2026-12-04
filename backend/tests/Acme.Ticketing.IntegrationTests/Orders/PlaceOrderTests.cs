using System.Net;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Acme.Ticketing.IntegrationTests.Orders;

/// <summary>US1, contracts/my-orders-api.md "Place" (T024).</summary>
public sealed class PlaceOrderTests(ApiFactory factory) : OrderTestBase(factory)
{
    [Fact]
    public async Task Us1_1_an_order_holds_its_tickets_with_the_total_and_the_hold_end()
    {
        var (eventId, ticketTypeId) = await ArrangeOnSaleAsync(quantity: 100, price: 25.00m);
        var attendee = Attendee();

        var response = await PostAsync(attendee, MyOrders, PlaceBody(eventId, (ticketTypeId, 3)));

        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var text = await response.Content.ReadAsStringAsync();
        text.ShouldNotContain("tenant", Case.Insensitive);
        var order = (await ReadJsonAsync(response))["data"]!;
        var orderId = order["id"]!.GetValue<Guid>();
        response.Headers.Location!.ToString().ShouldEndWith($"/api/v1/me/orders/{orderId}");
        order["status"]!.GetValue<string>().ShouldBe("awaitingPayment");
        NumberText(order["total"]!).ShouldBe("75.00");
        order["currency"]!.GetValue<string>().ShouldBe("EUR");
        order["ticketCount"]!.GetValue<int>().ShouldBe(3);
        order["eventId"]!.GetValue<Guid>().ShouldBe(eventId);
        order["eventTitle"]!.GetValue<string>().ShouldBe("Spring Concert");
        var placedAt = order["placedAt"]!.GetValue<DateTimeOffset>();
        order["holdExpiresAt"]!.GetValue<DateTimeOffset>().ShouldBe(placedAt.AddMinutes(15));
        order["payment"].ShouldBeNull();
        order["tickets"]!.AsArray().ShouldBeEmpty();
        var line = order["lines"]!.AsArray().Single()!;
        line["ticketTypeId"]!.GetValue<Guid>().ShouldBe(ticketTypeId);
        line["ticketTypeName"]!.GetValue<string>().ShouldBe("General admission");
        NumberText(line["unitPrice"]!).ShouldBe("25.00");
        NumberText(line["lineTotal"]!).ShouldBe("75.00");

        var audit = (await TestData.ReadAuditRecordsAsync(Factory.ConnectionString, orderId)).ShouldHaveSingleItem();
        audit.Action.ShouldBe("order.placed");
        audit.ActorId.ShouldBe("attendee-1");
        audit.ItemType.ShouldBe("order");

        var ticketType = await TicketTypeAsync(eventId, ticketTypeId);
        ticketType["ticketsAvailable"]!.GetValue<int>().ShouldBe(97);
        ticketType["ticketsHeld"]!.GetValue<int>().ShouldBe(3);
        ticketType["ticketsSold"]!.GetValue<int>().ShouldBe(0);
    }

    [Fact]
    public async Task A_255_character_buyer_email_is_refused()
    {
        var (eventId, ticketTypeId) = await ArrangeOnSaleAsync();
        var body = PlaceBody(eventId, (ticketTypeId, 1));
        body["buyerEmail"] = new string('a', 255 - "@example.com".Length) + "@example.com";

        (await FieldErrorAsync(await PostAsync(Attendee(), MyOrders, body), "buyerEmail")).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task Us1_2_more_than_remain_is_not_enough_tickets_naming_what_remains_and_nothing_is_held()
    {
        var (eventId, ticketTypeId) = await ArrangeOnSaleAsync(quantity: 2);

        var response = await PostAsync(Attendee(), MyOrders, PlaceBody(eventId, (ticketTypeId, 3)));

        var problem = await ProblemAsync(response, HttpStatusCode.BadRequest);
        problem["type"]!.GetValue<string>().ShouldEndWith("/not-enough-tickets");
        var shortage = problem["shortages"]!.AsArray().Single()!;
        shortage["ticketTypeId"]!.GetValue<Guid>().ShouldBe(ticketTypeId);
        shortage["ticketTypeName"]!.GetValue<string>().ShouldBe("General admission");
        shortage["requested"]!.GetValue<int>().ShouldBe(3);
        shortage["available"]!.GetValue<int>().ShouldBe(2);
        problem["errors"]!["lines[0].quantity"]![0]!.GetValue<string>().ShouldBe("Only 2 tickets of General admission remain.");
        (await CountAsync("orders")).ShouldBe(0);
        (await AvailableAsync(eventId, ticketTypeId)).ShouldBe(2);
    }

    [Fact]
    public async Task Us1_4_an_order_where_one_type_is_short_is_refused_whole()
    {
        var eventId = await InsertEventAsync();
        var plenty = await InsertTicketTypeAsync(eventId, quantity: 100, name: "Plenty");
        var short1 = await InsertTicketTypeAsync(eventId, quantity: 1, name: "Short");

        var response = await PostAsync(Attendee(), MyOrders, PlaceBody(eventId, (plenty, 2), (short1, 2)));

        var problem = await ProblemAsync(response, HttpStatusCode.BadRequest);
        problem["shortages"]!.AsArray().Single()!["ticketTypeName"]!.GetValue<string>().ShouldBe("Short");
        problem["errors"]!["lines[1].quantity"].ShouldNotBeNull();
        (await CountAsync("orders")).ShouldBe(0);
        (await AvailableAsync(eventId, plenty)).ShouldBe(100);
        (await AvailableAsync(eventId, short1)).ShouldBe(1);
    }

    [Fact]
    public async Task Us1_5_a_ticket_type_outside_its_sales_period_is_not_on_sale()
    {
        var eventId = await InsertEventAsync();
        var notStarted = await InsertTicketTypeAsync(eventId, name: "Later", salesStartsAt: DateTimeOffset.UtcNow.AddDays(1));
        var ended = await InsertTicketTypeAsync(eventId, name: "Earlier", salesStartsAt: DateTimeOffset.UtcNow.AddDays(-3), salesEndsAt: DateTimeOffset.UtcNow.AddDays(-1));

        (await FieldErrorAsync(await PostAsync(Attendee(), MyOrders, PlaceBody(eventId, (notStarted, 1))), "lines[0].ticketTypeId"))
            .ShouldBe("Later is not on sale.");
        (await FieldErrorAsync(await PostAsync(Attendee(), MyOrders, PlaceBody(eventId, (ended, 1))), "lines[0].ticketTypeId"))
            .ShouldBe("Earlier is not on sale.");
        (await CountAsync("orders")).ShouldBe(0);
    }

    [Fact]
    public async Task Us1_5_an_ended_or_deleted_event_is_not_on_sale()
    {
        var ended = await InsertEventAsync(startsAt: DateTimeOffset.UtcNow.AddHours(-5), endsAt: DateTimeOffset.UtcNow.AddHours(-1));
        var endedType = await InsertTicketTypeAsync(ended);
        var deleted = await InsertEventAsync(isDeleted: true);
        var deletedType = await InsertTicketTypeAsync(deleted);

        (await FieldErrorAsync(await PostAsync(Attendee(), MyOrders, PlaceBody(ended, (endedType, 1))), "eventId")).ShouldBe("The event is not on sale.");
        (await FieldErrorAsync(await PostAsync(Attendee(), MyOrders, PlaceBody(deleted, (deletedType, 1))), "eventId")).ShouldBe("The event is not on sale.");
        (await CountAsync("orders")).ShouldBe(0);
    }

    [Fact]
    public async Task Us1_5_an_event_that_ends_while_the_clock_moves_on_is_no_longer_on_sale()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var timed = new ApiFactory(new ApiFactoryOptions
        {
            ConfigureServices = services => services.AddSingleton<TimeProvider>(clock),
        });
        var attendee = timed.CreateClient(TestTokens.Attendee(1, TestData.OrganizerA));
        var eventId = await InsertEventAsync(startsAt: DateTimeOffset.UtcNow.AddHours(1), endsAt: DateTimeOffset.UtcNow.AddHours(3));
        var typeId = await InsertTicketTypeAsync(eventId);

        (await PostAsync(attendee, MyOrders, PlaceBody(eventId, (typeId, 1)))).StatusCode.ShouldBe(HttpStatusCode.Created);
        clock.Advance(TimeSpan.FromHours(4));

        (await FieldErrorAsync(await PostAsync(attendee, MyOrders, PlaceBody(eventId, (typeId, 1))), "eventId")).ShouldBe("The event is not on sale.");
    }

    [Fact]
    public async Task Us1_7_each_field_problem_is_listed_under_its_own_key()
    {
        var eventId = await InsertEventAsync();
        var a = await InsertTicketTypeAsync(eventId, name: "A");
        var b = await InsertTicketTypeAsync(eventId, name: "B");
        var body = PlaceBody(eventId, (a, 11), (b, 0), (a, 1));
        body["buyerName"] = " ";
        body["buyerEmail"] = "not-an-email";

        var response = await PostAsync(Attendee(), MyOrders, body);

        var problem = await ProblemAsync(response, HttpStatusCode.BadRequest);
        var errors = problem["errors"]!.AsObject().Select(e => e.Key).ToList();
        errors.ShouldContain("lines");
        errors.ShouldContain("lines[1].quantity");
        errors.ShouldContain("lines[2].ticketTypeId");
        errors.ShouldContain("buyerName");
        errors.ShouldContain("buyerEmail");
        (await CountAsync("orders")).ShouldBe(0);
    }

    /// <summary>T127, FR-301: the per-order cap is inclusive, so exactly 10 pass and 11 fail.</summary>
    [Fact]
    public async Task An_order_of_exactly_ten_tickets_is_accepted_and_eleven_are_refused()
    {
        var eventId = await InsertEventAsync();
        var a = await InsertTicketTypeAsync(eventId, name: "A");
        var b = await InsertTicketTypeAsync(eventId, name: "B");

        var accepted = await PostAsync(Attendee(), MyOrders, PlaceBody(eventId, (a, 6), (b, 4)));
        var refused = await PostAsync(Attendee(), MyOrders, PlaceBody(eventId, (a, 6), (b, 5)));

        accepted.StatusCode.ShouldBe(HttpStatusCode.Created, await accepted.Content.ReadAsStringAsync());
        (await FieldErrorAsync(refused, "lines")).ShouldContain("10");
        (await CountAsync("orders")).ShouldBe(1);
    }

    [Fact]
    public async Task A_configured_maximum_replaces_the_default_of_ten()
    {
        await using var limited = new ApiFactory(new ApiFactoryOptions { Settings = new Dictionary<string, string?> { ["Orders:MaxTicketsPerOrder"] = "3" } });
        var eventId = await InsertEventAsync();
        var a = await InsertTicketTypeAsync(eventId, name: "A");
        using var attendee = limited.CreateClient(TestTokens.Attendee(1, TestData.OrganizerA));

        var accepted = await PostAsync(attendee, MyOrders, PlaceBody(eventId, (a, 3)));
        var refused = await PostAsync(attendee, MyOrders, PlaceBody(eventId, (a, 4)));

        accepted.StatusCode.ShouldBe(HttpStatusCode.Created, await accepted.Content.ReadAsStringAsync());
        (await FieldErrorAsync(refused, "lines")).ShouldContain("3");
    }

    [Theory]
    [InlineData(200, true)]
    [InlineData(201, false)]
    public async Task A_buyer_name_of_200_characters_is_accepted_and_201_is_refused(int length, bool accepted)
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var body = PlaceBody(eventId, (typeId, 1));
        body["buyerName"] = new string('n', length);

        var response = await PostAsync(Attendee(), MyOrders, body);

        if (accepted)
        {
            response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        }
        else
        {
            (await FieldErrorAsync(response, "buyerName")).ShouldContain("200");
        }
    }

    [Fact]
    public async Task A_negative_quantity_is_refused_on_its_line()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();

        var response = await PostAsync(Attendee(), MyOrders, PlaceBody(eventId, (typeId, -1)));

        (await FieldErrorAsync(response, "lines[0].quantity")).ShouldNotBeEmpty();
        (await CountAsync("orders")).ShouldBe(0);
    }

    [Fact]
    public async Task No_lines_and_more_than_ten_lines_are_refused()
    {
        var eventId = await InsertEventAsync();

        (await FieldErrorAsync(await PostAsync(Attendee(), MyOrders, PlaceBody(eventId)), "lines")).ShouldBe("An order must have between 1 and 10 lines.");
        var many = new List<(Guid, int)>();
        for (var i = 0; i < 11; i++)
        {
            many.Add((Guid.CreateVersion7(), 1));
        }

        (await FieldErrorAsync(await PostAsync(Attendee(), MyOrders, PlaceBody(eventId, [.. many])), "lines")).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task A_zero_total_order_is_paid_at_once_with_its_tickets()
    {
        var eventId = await InsertEventAsync();
        var free = await InsertTicketTypeAsync(eventId, price: 0m, name: "Free entry");

        var order = await PlaceAsync(Attendee(), eventId, (free, 2));

        order["status"]!.GetValue<string>().ShouldBe("paid");
        order["holdExpiresAt"].ShouldBeNull();
        order["paidAt"].ShouldNotBeNull();
        var tickets = order["tickets"]!.AsArray();
        tickets.Count.ShouldBe(2);
        tickets.ShouldAllBe(t => t!["status"]!.GetValue<string>() == "valid" && t["code"]!.GetValue<string>().Length == 26);
        (await TicketTypeAsync(eventId, free))["ticketsSold"]!.GetValue<int>().ShouldBe(2);
        (await TestData.ReadAuditRecordsAsync(Factory.ConnectionString, order["id"]!.GetValue<Guid>())).Select(r => r.Action)
            .ShouldBe(["order.placed", "order.paid"], ignoreOrder: true);
        Factory.Payments.ChargeCalls.ShouldBe(0);
    }

    [Fact]
    public async Task A_ticket_type_of_another_event_is_refused_naming_its_line()
    {
        var eventId = await InsertEventAsync();
        var mine = await InsertTicketTypeAsync(eventId);
        var otherEvent = await InsertEventAsync();
        var theirs = await InsertTicketTypeAsync(otherEvent);

        (await FieldErrorAsync(await PostAsync(Attendee(), MyOrders, PlaceBody(eventId, (mine, 1), (theirs, 1))), "lines[1].ticketTypeId"))
            .ShouldBe("This ticket type is not part of the event.");
    }

    [Fact]
    public async Task Another_organizers_event_is_not_on_sale()
    {
        var foreign = await InsertEventAsync(tenantId: TestData.OrganizerB);
        var foreignType = await InsertTicketTypeAsync(foreign, tenantId: TestData.OrganizerB);

        (await FieldErrorAsync(await PostAsync(Attendee(), MyOrders, PlaceBody(foreign, (foreignType, 1))), "eventId")).ShouldBe("The event is not on sale.");
        (await CountAsync("orders")).ShouldBe(0);
    }

    /// <summary>Research R57 defence in depth: an order already placed with the key is returned even without the claim record.</summary>
    [Fact]
    public async Task Placing_again_with_the_key_of_an_order_returns_that_order()
    {
        var (eventId, ticketTypeId) = await ArrangeOnSaleAsync();
        var attendee = Attendee();
        var first = await PostAsync(attendee, MyOrders, PlaceBody(eventId, (ticketTypeId, 1)), "same-key");
        var firstId = (await ReadJsonAsync(first))["data"]!["id"]!.GetValue<Guid>();
        await OrderTestHelpers.ExecuteAsync(Factory.ConnectionString, "DELETE FROM idempotency_records");

        var again = await PostAsync(attendee, MyOrders, PlaceBody(eventId, (ticketTypeId, 1)), "same-key");

        again.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await ReadJsonAsync(again))["data"]!["id"]!.GetValue<Guid>().ShouldBe(firstId);
        (await CountAsync("orders")).ShouldBe(1);
    }
}
