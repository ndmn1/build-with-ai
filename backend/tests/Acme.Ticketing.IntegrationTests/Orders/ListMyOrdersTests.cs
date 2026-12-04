using System.Net;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Orders;

/// <summary>US4, contracts/my-orders-api.md "List" (T083).</summary>
public sealed class ListMyOrdersTests(ApiFactory factory) : OrderTestBase(factory)
{
    [Fact]
    public async Task Us4_1_three_orders_are_listed_newest_first_with_paging_in_meta()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var spec = new[] { new OrderTestHelpers.LineSpec(typeId, 1) };
        var oldest = await OrderTestHelpers.InsertOrderAsync(Factory.ConnectionString, TestData.OrganizerA, eventId, "attendee-1", "cancelled", spec, placedAt: DateTimeOffset.UtcNow.AddHours(-3));
        var middle = await OrderTestHelpers.InsertOrderAsync(Factory.ConnectionString, TestData.OrganizerA, eventId, "attendee-1", "paid", spec, placedAt: DateTimeOffset.UtcNow.AddHours(-2), tickets: true);
        var newest = await OrderTestHelpers.InsertOrderAsync(Factory.ConnectionString, TestData.OrganizerA, eventId, "attendee-1", "awaiting_payment", spec, placedAt: DateTimeOffset.UtcNow);

        var body = await ReadJsonAsync(await Attendee().GetAsync(MyOrders));

        body["data"]!.AsArray().Select(o => o!["id"]!.GetValue<Guid>()).ShouldBe([newest, middle, oldest]);
        body["meta"]!["page"]!.GetValue<int>().ShouldBe(1);
        body["meta"]!["pageSize"]!.GetValue<int>().ShouldBe(20);
        body["meta"]!["totalCount"]!.GetValue<int>().ShouldBe(3);
        body["meta"]!["totalPages"]!.GetValue<int>().ShouldBe(1);
        var item = body["data"]![0]!.AsObject();
        item.Select(p => p.Key).ShouldBe(["id", "eventId", "eventTitle", "status", "currency", "total", "ticketCount", "placedAt", "holdExpiresAt"], ignoreOrder: true);
        item["eventTitle"]!.GetValue<string>().ShouldBe("Spring Concert");
    }

    [Fact]
    public async Task Equal_placed_times_are_ordered_by_id_descending()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var at = DateTimeOffset.UtcNow.AddMinutes(-5);
        var ids = new List<Guid>();
        for (var i = 0; i < 4; i++)
        {
            ids.Add(await OrderTestHelpers.InsertOrderAsync(Factory.ConnectionString, TestData.OrganizerA, eventId, "attendee-1", "cancelled", [new OrderTestHelpers.LineSpec(typeId, 1)], placedAt: at));
        }

        var body = await ReadJsonAsync(await Attendee().GetAsync(MyOrders));

        body["data"]!.AsArray().Select(o => o!["id"]!.GetValue<Guid>()).ShouldBe(ids.OrderByDescending(i => i));
    }

    [Fact]
    public async Task Only_the_attendees_own_orders_are_listed()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var spec = new[] { new OrderTestHelpers.LineSpec(typeId, 1) };
        var mine = await OrderTestHelpers.InsertOrderAsync(Factory.ConnectionString, TestData.OrganizerA, eventId, "attendee-1", "cancelled", spec);
        await OrderTestHelpers.InsertOrderAsync(Factory.ConnectionString, TestData.OrganizerA, eventId, "attendee-2", "cancelled", spec);
        var foreignEvent = await InsertEventAsync(tenantId: TestData.OrganizerB);
        var foreignType = await InsertTicketTypeAsync(foreignEvent, tenantId: TestData.OrganizerB);
        await OrderTestHelpers.InsertOrderAsync(Factory.ConnectionString, TestData.OrganizerB, foreignEvent, "attendee-1", "cancelled", [new OrderTestHelpers.LineSpec(foreignType, 1)]);

        var body = await ReadJsonAsync(await Attendee().GetAsync(MyOrders));

        body["data"]!.AsArray().Select(o => o!["id"]!.GetValue<Guid>()).ShouldBe([mine]);
        body["meta"]!["totalCount"]!.GetValue<int>().ShouldBe(1);
    }

    [Fact]
    public async Task A_page_past_the_end_is_empty_with_correct_meta()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        await OrderTestHelpers.InsertOrderAsync(Factory.ConnectionString, TestData.OrganizerA, eventId, "attendee-1", "cancelled", [new OrderTestHelpers.LineSpec(typeId, 1)]);

        var body = await ReadJsonAsync(await Attendee().GetAsync($"{MyOrders}?page=5&pageSize=10"));

        body["data"]!.AsArray().ShouldBeEmpty();
        body["meta"]!["totalCount"]!.GetValue<int>().ShouldBe(1);
        body["meta"]!["totalPages"]!.GetValue<int>().ShouldBe(1);
    }

    [Theory]
    [InlineData("pageSize=0")]
    [InlineData("pageSize=101")]
    [InlineData("page=0")]
    [InlineData("status=paid")]
    public async Task Invalid_paging_and_unknown_parameters_are_400(string query)
    {
        (await Attendee().GetAsync($"{MyOrders}?{query}")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task An_order_past_its_hold_is_listed_as_expired()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        await OrderTestHelpers.InsertOrderAsync(
            Factory.ConnectionString, TestData.OrganizerA, eventId, "attendee-1", "awaiting_payment", [new OrderTestHelpers.LineSpec(typeId, 1)],
            holdExpiresAt: DateTimeOffset.UtcNow.AddMinutes(-1), placedAt: DateTimeOffset.UtcNow.AddMinutes(-20));

        var body = await ReadJsonAsync(await Attendee().GetAsync(MyOrders));

        body["data"]![0]!["status"]!.GetValue<string>().ShouldBe("expired");
    }
}
