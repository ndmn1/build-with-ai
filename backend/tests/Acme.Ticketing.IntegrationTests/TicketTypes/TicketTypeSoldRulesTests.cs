using System.Net;
using System.Net.Http.Json;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using static Acme.Ticketing.IntegrationTests.Infrastructure.OrderTestHelpers;

namespace Acme.Ticketing.IntegrationTests.TicketTypes;

/// <summary>
/// contracts/catalog-changes.md: the availability fields (T027) and the FR-321 rules on ticket types with sold or held
/// tickets (T096, US5-4).
/// </summary>
public sealed class TicketTypeSoldRulesTests(ApiFactory factory) : OrderTestBase(factory)
{
    [Fact]
    public async Task Sold_held_and_available_count_paid_and_holding_orders_only()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync(quantity: 100);
        var now = DateTimeOffset.UtcNow;
        await Insert(eventId, typeId, "paid", 5);
        await Insert(eventId, typeId, "awaiting_payment", 3);
        await Insert(eventId, typeId, "awaiting_payment", 7, hold: now.AddMinutes(-5), grace: now.AddMinutes(5));
        await Insert(eventId, typeId, "awaiting_payment", 11, hold: now.AddMinutes(-5));
        await Insert(eventId, typeId, "cancelled", 13);
        await Insert(eventId, typeId, "expired", 17);
        await Insert(eventId, typeId, "refunded", 19);

        var single = await TicketTypeAsync(eventId, typeId);
        var listed = (await ReadJsonAsync(await Client.GetAsync($"/api/v1/events/{eventId}/ticket-types")))["data"]!.AsArray().Single()!;

        foreach (var view in new[] { single, listed })
        {
            view["ticketsSold"]!.GetValue<int>().ShouldBe(5);
            view["ticketsHeld"]!.GetValue<int>().ShouldBe(10);
            view["ticketsAvailable"]!.GetValue<int>().ShouldBe(85);
        }
    }

    [Fact]
    public async Task Availability_is_never_below_0_nor_above_the_quantity()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync(quantity: 5);
        await Insert(eventId, typeId, "paid", 8);
        var (otherEvent, emptyType) = await ArrangeOnSaleAsync(quantity: 5);

        (await AvailableAsync(eventId, typeId)).ShouldBe(0);
        (await AvailableAsync(otherEvent, emptyType)).ShouldBe(5);
    }

    [Fact]
    public async Task Us5_4_sold_or_held_tickets_block_lowering_the_quantity_changing_the_currency_and_deleting()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync(quantity: 100);
        await Insert(eventId, typeId, "paid", 30);
        await Insert(eventId, typeId, "awaiting_payment", 10);
        var before = await TicketTypeAsync(eventId, typeId);
        var version = before["version"]!.GetValue<long>();

        var lower = await Client.PutAsJsonAsync(Route(eventId, typeId), Body(quantity: 30, version: version));
        var currency = await Client.PutAsJsonAsync(Route(eventId, typeId), Body(quantity: 100, currency: "USD", version: version));
        var delete = await Client.DeleteAsync(Route(eventId, typeId));

        (await FieldErrorAsync(lower, "quantity")).ShouldBe("40 tickets of this type have been sold or are held; the quantity can't be lower.");
        (await FieldErrorAsync(currency, "currency")).ShouldBe("Tickets of this type have been sold; the currency can't change.");
        (await FieldErrorAsync(delete, "id")).ShouldBe("Tickets of this type have been sold; it can't be deleted.");
        (await TicketTypeAsync(eventId, typeId))["version"]!.GetValue<long>().ShouldBe(version);
    }

    [Fact]
    public async Task Raising_the_quantity_renaming_and_repricing_stay_allowed_and_leave_order_totals_unchanged()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync(quantity: 100);
        var orderId = await Insert(eventId, typeId, "paid", 40);
        var version = (await TicketTypeAsync(eventId, typeId))["version"]!.GetValue<long>();

        var update = await Client.PutAsJsonAsync(Route(eventId, typeId), Body(name: "Renamed", price: 99m, quantity: 120, version: version));
        var exactly = await Client.PutAsJsonAsync(Route(eventId, typeId), Body(name: "Renamed", price: 99m, quantity: 40, version: version + 1));

        update.StatusCode.ShouldBe(HttpStatusCode.OK, await update.Content.ReadAsStringAsync());
        exactly.StatusCode.ShouldBe(HttpStatusCode.OK, await exactly.Content.ReadAsStringAsync());
        (await ScalarAsync<decimal>(Factory.ConnectionString, "SELECT total FROM orders WHERE id = @id", orderId)).ShouldBe(1000.00m);
        (await ScalarAsync<string>(Factory.ConnectionString, "SELECT ticket_type_name FROM order_lines WHERE order_id = @id", orderId)).ShouldBe("General admission");
    }

    [Fact]
    public async Task A_ticket_type_only_on_cancelled_or_expired_orders_can_be_deleted_and_its_lines_keep_name_and_price()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync(quantity: 100);
        var cancelled = await Insert(eventId, typeId, "cancelled", 2);
        await Insert(eventId, typeId, "expired", 3);
        await Insert(eventId, typeId, "awaiting_payment", 4, hold: DateTimeOffset.UtcNow.AddMinutes(-1));

        var delete = await Client.DeleteAsync(Route(eventId, typeId));

        delete.StatusCode.ShouldBe(HttpStatusCode.NoContent, await delete.Content.ReadAsStringAsync());
        (await ScalarAsync<Guid?>(Factory.ConnectionString, "SELECT ticket_type_id FROM order_lines WHERE order_id = @id", cancelled)).ShouldBeNull();
        (await ScalarAsync<string>(Factory.ConnectionString, "SELECT ticket_type_name FROM order_lines WHERE order_id = @id", cancelled)).ShouldBe("General admission");
        (await ScalarAsync<decimal>(Factory.ConnectionString, "SELECT unit_price FROM order_lines WHERE order_id = @id", cancelled)).ShouldBe(25.00m);
    }

    private static string Route(Guid eventId, Guid id) => $"/api/v1/events/{eventId}/ticket-types/{id}";

    private static Dictionary<string, object?> Body(string name = "General admission", decimal price = 25m, int quantity = 100, string currency = "EUR", long version = 1) => new()
    {
        ["name"] = name,
        ["price"] = price,
        ["currency"] = currency,
        ["quantity"] = quantity,
        ["version"] = version,
    };

    private Task<Guid> Insert(Guid eventId, Guid typeId, string status, int quantity, DateTimeOffset? hold = null, DateTimeOffset? grace = null) =>
        InsertOrderAsync(
            Factory.ConnectionString,
            TestData.OrganizerA,
            eventId,
            $"attendee-{Guid.NewGuid():N}",
            status,
            [new LineSpec(typeId, quantity)],
            holdExpiresAt: hold,
            graceEndsAt: grace);
}
