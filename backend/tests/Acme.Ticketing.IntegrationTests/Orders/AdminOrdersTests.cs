using System.Net;
using Acme.Ticketing.Infrastructure.Payments;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Acme.Ticketing.IntegrationTests.Orders;

/// <summary>US5, contracts/orders-api.md: list, get and refund (T092, T093, T094, T095, T097).</summary>
public sealed class AdminOrdersTests(ApiFactory factory) : OrderTestBase(factory)
{
    private HttpClient Manager => ClientFor("manager", TestData.OrganizerA, [TestTokens.EventManager]);

    /// <summary>T131, FR-319, edge case "page beyond the last page".</summary>
    [Fact]
    public async Task A_page_beyond_the_last_page_is_empty_with_the_true_paging_information()
    {
        var eventId = await InsertEventAsync();
        var typeId = await InsertTicketTypeAsync(eventId);
        for (var i = 0; i < 3; i++)
        {
            await OrderTestHelpers.InsertOrderAsync(
                Factory.ConnectionString, TestData.OrganizerA, eventId, $"a{i}", "paid", [new(typeId, 1)], tickets: true, placedAt: DateTimeOffset.UtcNow.AddMinutes(-i));
        }

        var response = await Client.GetAsync($"{AdminOrders}?page=5&pageSize=2");

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var json = await ReadJsonAsync(response);
        json["data"]!.AsArray().ShouldBeEmpty();
        json["meta"]!["totalCount"]!.GetValue<int>().ShouldBe(3);
        json["meta"]!["totalPages"]!.GetValue<int>().ShouldBe(2);
        json["meta"]!["page"]!.GetValue<int>().ShouldBe(5);
    }

    /// <summary>T131, FR-326: orders are soft-deleted only and never changed through a generic route, so every order route is a GET or one of the POST actions.</summary>
    [Fact]
    public void No_order_route_deletes_or_replaces_an_order()
    {
        var endpoints = Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is { } text
                && (text.StartsWith("api/v{version:apiVersion}/me/orders", StringComparison.OrdinalIgnoreCase) || text.StartsWith("api/v{version:apiVersion}/orders", StringComparison.OrdinalIgnoreCase)))
            .ToList();

        endpoints.Count.ShouldBe(8);
        var methods = endpoints.SelectMany(e => e.Metadata.OfType<HttpMethodMetadata>().SelectMany(m => m.HttpMethods)).ToList();
        methods.ShouldAllBe(m => m == "GET" || m == "POST");
        foreach (var post in endpoints.Where(e => e.Metadata.OfType<HttpMethodMetadata>().Any(m => m.HttpMethods.Contains("POST"))))
        {
            post.RoutePattern.RawText.ShouldNotBeNull().ShouldMatch(@"^api/v\{version:apiVersion\}/(me/orders(/\{[^/]+\}/(pay|cancel))?|orders/\{[^/]+\}/refund)$");
        }
    }

    [Fact]
    public async Task Us5_1_the_list_shows_buyers_filters_and_sorts_with_an_id_tie_break()
    {
        var eventId = await InsertEventAsync(title: "Concert A");
        var otherEvent = await InsertEventAsync(title: "Concert B");
        var general = await InsertTicketTypeAsync(eventId, name: "General");
        var vip = await InsertTicketTypeAsync(eventId, name: "VIP", price: 100m);
        var other = await InsertTicketTypeAsync(otherEvent);
        var cs = Factory.ConnectionString;
        var paid = await OrderTestHelpers.InsertOrderAsync(cs, TestData.OrganizerA, eventId, "a1", "paid", [new(general, 2)], tickets: true, placedAt: DateTimeOffset.UtcNow.AddHours(-3), buyerEmail: "Ada@Example.com");
        var awaiting = await OrderTestHelpers.InsertOrderAsync(cs, TestData.OrganizerA, eventId, "a2", "awaiting_payment", [new(vip, 1, 100m, "VIP")], holdExpiresAt: DateTimeOffset.UtcNow.AddMinutes(10), placedAt: DateTimeOffset.UtcNow.AddHours(-2), buyerEmail: "bob@example.com", buyerName: "Bob");
        var expired = await OrderTestHelpers.InsertOrderAsync(cs, TestData.OrganizerA, eventId, "a3", "awaiting_payment", [new(general, 1)], holdExpiresAt: DateTimeOffset.UtcNow.AddMinutes(-5), placedAt: DateTimeOffset.UtcNow.AddHours(-1), buyerEmail: "zed@example.com");
        var elsewhere = await OrderTestHelpers.InsertOrderAsync(cs, TestData.OrganizerA, otherEvent, "a1", "cancelled", [new(other, 1)], placedAt: DateTimeOffset.UtcNow, buyerEmail: "zed@example.com");

        async Task<List<Guid>> IdsAsync(string query)
        {
            var response = await Client.GetAsync($"{AdminOrders}{query}");
            response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            return [.. (await ReadJsonAsync(response))["data"]!.AsArray().Select(o => o!["id"]!.GetValue<Guid>())];
        }

        (await IdsAsync(string.Empty)).ShouldBe([elsewhere, expired, awaiting, paid]);
        (await IdsAsync($"?eventId={otherEvent}")).ShouldBe([elsewhere]);
        (await IdsAsync($"?ticketTypeId={vip}")).ShouldBe([awaiting]);
        (await IdsAsync("?status=paid")).ShouldBe([paid]);
        (await IdsAsync("?status=awaitingPayment")).ShouldBe([awaiting]);
        (await IdsAsync("?status=expired")).ShouldBe([expired]);
        (await IdsAsync("?buyerEmail=ADA@example.com")).ShouldBe([paid]);
        (await IdsAsync("?sortDirection=asc")).ShouldBe([paid, awaiting, expired, elsewhere]);
        var from = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddHours(-2.5).ToString("O"));
        var to = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddMinutes(-90).ToString("O"));
        (await IdsAsync($"?placedFrom={from}&placedTo={to}")).ShouldBe([awaiting]);

        var first = (await ReadJsonAsync(await Client.GetAsync($"{AdminOrders}?buyerEmail=bob@example.com")))["data"]![0]!;
        first["buyerName"]!.GetValue<string>().ShouldBe("Bob");
        first["buyerEmail"]!.GetValue<string>().ShouldBe("bob@example.com");
    }

    [Theory]
    [InlineData("unknown=1")]
    [InlineData("sortBy=buyerName")]
    [InlineData("status=bogus")]
    [InlineData("sortDirection=up")]
    [InlineData("placedFrom=2026-12-03T10:00:00")]
    public async Task Unknown_parameters_and_invalid_values_are_400(string query)
    {
        (await Client.GetAsync($"{AdminOrders}?{query}")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Placed_from_must_be_before_placed_to()
    {
        var t = Uri.EscapeDataString("2026-12-03T10:00:00Z");

        (await FieldErrorAsync(await Client.GetAsync($"{AdminOrders}?placedFrom={t}&placedTo={t}"), "placedFrom")).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task Get_shows_every_payment_attempt_oldest_first_and_the_attendee()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var attendee = Attendee(7);
        var orderId = (await PlaceAsync(attendee, eventId, (typeId, 1)))["id"]!.GetValue<Guid>();
        await PostAsync(attendee, PayRoute(orderId), new { paymentToken = "tok_sandbox_decline_card_declined" });
        await PayAsync(attendee, orderId);

        var order = (await ReadJsonAsync(await Client.GetAsync(AdminOrder(orderId))))["data"]!;

        order["attendeeId"]!.GetValue<string>().ShouldBe("attendee-7");
        order["createdBy"]!.GetValue<string>().ShouldBe("attendee-7");
        var payments = order["payments"]!.AsArray();
        payments.Select(p => p!["outcome"]!.GetValue<string>()).ShouldBe(["declined", "succeeded"]);
        payments[0]!["declineReason"]!.GetValue<string>().ShouldBe("The card was declined.");
        payments.ShouldAllBe(p => p!["kind"]!.GetValue<string>() == "charge");
        order.ToJsonString().ShouldNotContain("tenant", Case.Insensitive);
    }

    [Fact]
    public async Task Get_of_another_organizers_order_is_404()
    {
        var foreignEvent = await InsertEventAsync(tenantId: TestData.OrganizerB);
        var foreignType = await InsertTicketTypeAsync(foreignEvent, tenantId: TestData.OrganizerB);
        var orderId = await OrderTestHelpers.InsertOrderAsync(
            Factory.ConnectionString, TestData.OrganizerB, foreignEvent, "attendee-1", "paid", [new(foreignType, 1)], tickets: true);

        (await Client.GetAsync(AdminOrder(orderId))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Us5_2_a_refund_voids_the_tickets_frees_availability_and_writes_one_audit_record()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var attendee = Attendee();
        var orderId = (await PlaceAsync(attendee, eventId, (typeId, 3)))["id"]!.GetValue<Guid>();
        await PayAsync(attendee, orderId);

        var response = await PostAsync(Client, RefundRoute(orderId), null);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var order = (await ReadJsonAsync(response))["data"]!;
        order["status"]!.GetValue<string>().ShouldBe("refunded");
        order["tickets"]!.AsArray().ShouldAllBe(t => t!["status"]!.GetValue<string>() == "void");
        order["payments"]!.AsArray().Select(p => p!["kind"]!.GetValue<string>()).ShouldBe(["charge", "refund"]);
        var refund = Factory.Payments.Refunds.ShouldHaveSingleItem();
        refund.AmountMinorUnits.ShouldBe(7500);
        var ticketType = await TicketTypeAsync(eventId, typeId);
        ticketType["ticketsSold"]!.GetValue<int>().ShouldBe(0);
        ticketType["ticketsAvailable"]!.GetValue<int>().ShouldBe(100);
        var record = (await TestData.ReadAuditRecordsAsync(Factory.ConnectionString, orderId)).Single(a => a.Action == "order.refunded");
        record.ActorId.ShouldBe("test-admin");
        record.ActorName.ShouldBe("Test Admin");
        record.CorrelationId.ShouldNotBeNullOrEmpty();
        record.Changes.Select(c => c.Field).ShouldBe(["status", "amount", "currency", "providerReference"]);
    }

    [Fact]
    public async Task Us5_3_orders_that_are_not_paid_or_already_refunded_are_400()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var spec = new[] { new OrderTestHelpers.LineSpec(typeId, 1) };
        var cs = Factory.ConnectionString;
        var awaiting = await OrderTestHelpers.InsertOrderAsync(cs, TestData.OrganizerA, eventId, "a", "awaiting_payment", spec);
        var cancelled = await OrderTestHelpers.InsertOrderAsync(cs, TestData.OrganizerA, eventId, "a", "cancelled", spec);
        var expired = await OrderTestHelpers.InsertOrderAsync(cs, TestData.OrganizerA, eventId, "a", "expired", spec);
        var refunded = await OrderTestHelpers.InsertOrderAsync(cs, TestData.OrganizerA, eventId, "a", "refunded", spec, tickets: true);

        foreach (var id in new[] { awaiting, cancelled, expired })
        {
            (await FieldErrorAsync(await PostAsync(Client, RefundRoute(id), null), "orderId")).ShouldBe("Only paid orders can be refunded.");
        }

        (await FieldErrorAsync(await PostAsync(Client, RefundRoute(refunded), null), "orderId")).ShouldBe("This order is already refunded.");
        Factory.Payments.RefundCalls.ShouldBe(0);
    }

    [Fact]
    public async Task A_replayed_refund_returns_the_stored_200_and_an_event_manager_is_403()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var attendee = Attendee();
        var orderId = (await PlaceAsync(attendee, eventId, (typeId, 1)))["id"]!.GetValue<Guid>();
        await PayAsync(attendee, orderId);

        (await PostAsync(Manager, RefundRoute(orderId), null)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var first = await PostAsync(Client, RefundRoute(orderId), null, "refund-key");
        var second = await PostAsync(Client, RefundRoute(orderId), null, "refund-key");

        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        second.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await second.Content.ReadAsStringAsync()).ShouldBe(await first.Content.ReadAsStringAsync());
        Factory.Payments.RefundCalls.ShouldBe(1);
    }

    [Fact]
    public async Task A_missing_key_on_refund_is_a_400_and_the_order_stays_paid()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var attendee = Attendee();
        var orderId = (await PlaceAsync(attendee, eventId, (typeId, 1)))["id"]!.GetValue<Guid>();
        await PayAsync(attendee, orderId);

        var response = await Client.PostAsync(RefundRoute(orderId), null);

        (await FieldErrorAsync(response, "Idempotency-Key")).ShouldNotBeEmpty();
        Factory.Payments.RefundCalls.ShouldBe(0);
        (await OrderTestHelpers.ScalarAsync<string>(Factory.ConnectionString, "SELECT status FROM orders WHERE id = @id", orderId)).ShouldBe("paid");
    }

    [Fact]
    public async Task A_declined_refund_is_502_unchanged_and_the_same_key_can_retry_with_two_attempts()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var attendee = Attendee();
        var orderId = (await PlaceAsync(attendee, eventId, (typeId, 1)))["id"]!.GetValue<Guid>();
        await PayAsync(attendee, orderId);
        Factory.Payments.ScriptRefunds(new SimulatedResponse(SimulatedBehaviour.Decline, "Refund window closed."));

        var declined = await PostAsync(Client, RefundRoute(orderId), null, "r-key");

        var problem = await ProblemAsync(declined, HttpStatusCode.BadGateway);
        problem["type"]!.GetValue<string>().ShouldEndWith("/refund-declined");
        problem["declineReason"]!.GetValue<string>().ShouldBe("Refund window closed.");
        (await OrderTestHelpers.ScalarAsync<string>(Factory.ConnectionString, "SELECT status FROM orders WHERE id = @id", orderId)).ShouldBe("paid");
        (await TestData.ReadAuditRecordsAsync(Factory.ConnectionString, orderId)).ShouldNotContain(a => a.Action == "order.refunded");

        var retried = await PostAsync(Client, RefundRoute(orderId), null, "r-key");

        retried.StatusCode.ShouldBe(HttpStatusCode.OK, await retried.Content.ReadAsStringAsync());
        var payments = (await ReadJsonAsync(retried))["data"]!["payments"]!.AsArray().Where(p => p!["kind"]!.GetValue<string>() == "refund").ToList();
        payments.Select(p => p!["outcome"]!.GetValue<string>()).ShouldBe(["declined", "succeeded"]);
    }

    [Fact]
    public async Task An_unavailable_refund_is_503_and_the_same_key_later_refunds_exactly_once()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var attendee = Attendee();
        var orderId = (await PlaceAsync(attendee, eventId, (typeId, 1)))["id"]!.GetValue<Guid>();
        await PayAsync(attendee, orderId);
        Factory.Payments.ScriptRefunds(new SimulatedResponse(SimulatedBehaviour.UnavailableAfterRecording));
        Factory.Payments.LookupsUnavailable = true;

        var unavailable = await PostAsync(Client, RefundRoute(orderId), null, "r-503");

        unavailable.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        Factory.Payments.LookupsUnavailable = false;
        var retried = await PostAsync(Client, RefundRoute(orderId), null, "r-503");
        retried.StatusCode.ShouldBe(HttpStatusCode.OK, await retried.Content.ReadAsStringAsync());
        Factory.Payments.Refunds.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_zero_total_order_is_refunded_without_calling_the_provider()
    {
        var eventId = await InsertEventAsync();
        var free = await InsertTicketTypeAsync(eventId, price: 0m, name: "Free");
        var orderId = (await PlaceAsync(Attendee(), eventId, (free, 2)))["id"]!.GetValue<Guid>();

        var response = await PostAsync(Client, RefundRoute(orderId), null);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await ReadJsonAsync(response))["data"]!["status"]!.GetValue<string>().ShouldBe("refunded");
        Factory.Payments.RefundCalls.ShouldBe(0);
    }

    [Fact]
    public async Task Us5_7_two_administrators_refunding_at_once_cause_exactly_one_provider_refund()
    {
        for (var i = 0; i < 20; i++)
        {
            Factory.Payments.Reset();
            var (eventId, typeId) = await ArrangeOnSaleAsync();
            var attendee = Attendee(i + 1);
            var orderId = (await PlaceAsync(attendee, eventId, (typeId, 1)))["id"]!.GetValue<Guid>();
            await PayAsync(attendee, orderId);

            var responses = await Task.WhenAll(PostAsync(Client, RefundRoute(orderId), null), PostAsync(Client, RefundRoute(orderId), null));

            responses.Count(r => r.StatusCode == HttpStatusCode.OK).ShouldBe(1, $"repetition {i}");
            responses.Single(r => r.StatusCode != HttpStatusCode.OK).StatusCode.ShouldBeOneOf(HttpStatusCode.Conflict, HttpStatusCode.BadRequest);
            Factory.Payments.Refunds.Count.ShouldBe(1, $"repetition {i}");
        }
    }

    [Fact]
    public async Task Us5_5_an_event_with_paid_orders_or_payments_in_flight_cannot_be_deleted()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var attendee = Attendee();
        var orderId = (await PlaceAsync(attendee, eventId, (typeId, 1)))["id"]!.GetValue<Guid>();
        await PayAsync(attendee, orderId);

        var response = await Client.DeleteAsync($"/api/v1/events/{eventId}");

        (await ProblemAsync(response, HttpStatusCode.Conflict))["detail"]!.GetValue<string>().ShouldBe("The event has sold tickets and can't be deleted.");

        var other = await InsertEventAsync();
        var otherType = await InsertTicketTypeAsync(other);
        await OrderTestHelpers.InsertOrderAsync(
            Factory.ConnectionString, TestData.OrganizerA, other, "a", "awaiting_payment", [new(otherType, 1)],
            payments: [new OrderTestHelpers.PaymentSpec(Outcome: "unknown")]);
        (await Client.DeleteAsync($"/api/v1/events/{other}")).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task An_event_with_only_refunded_cancelled_or_expired_orders_can_be_deleted()
    {
        var eventId = await InsertEventAsync();
        var typeId = await InsertTicketTypeAsync(eventId);
        var spec = new[] { new OrderTestHelpers.LineSpec(typeId, 1) };
        await OrderTestHelpers.InsertOrderAsync(Factory.ConnectionString, TestData.OrganizerA, eventId, "a", "refunded", spec, tickets: true);
        await OrderTestHelpers.InsertOrderAsync(Factory.ConnectionString, TestData.OrganizerA, eventId, "a", "cancelled", spec);
        await OrderTestHelpers.InsertOrderAsync(Factory.ConnectionString, TestData.OrganizerA, eventId, "a", "expired", spec);

        (await Client.DeleteAsync($"/api/v1/events/{eventId}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }
}
