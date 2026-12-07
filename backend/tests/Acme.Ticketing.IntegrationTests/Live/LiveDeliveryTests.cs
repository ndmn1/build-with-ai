using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Acme.Ticketing.Application.Live;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Acme.Ticketing.IntegrationTests.Notifications;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using static Acme.Ticketing.IntegrationTests.Live.LiveTestSupport;

namespace Acme.Ticketing.IntegrationTests.Live;

/// <summary>
/// T080, Story 3 scenarios 1, 2 and 6, FR-1225 and FR-1227, through the real API, the Memory transport, the <c>live-updates</c> consumer, the
/// coalescer and the hub: who receives which update, what it holds, and that nothing a client sends is read.
/// </summary>
public sealed class LiveDeliveryTests(LiveFactory factory) : IntegrationTestBase(factory), IClassFixture<LiveFactory>
{
    private static readonly string[] AllowedNames =
    [
        "eventId", "asOf", "ticketTypes", "ticketTypeId", "sold", "held", "available", "orderId", "change", "ticketCount", "admitted", "kinds", "serverTime",
    ];

    [Fact]
    public async Task A_paid_order_gives_availability_to_all_three_roles_and_orders_to_administrators_and_managers_only()
    {
        using var scenario = Scenario(Factory);
        var (eventId, typeId) = await scenario.ArrangeOnSaleAsync(100);
        await using var admin = await ConnectAsync(Factory, TestTokens.OrganizerAdmin);
        await using var manager = await ConnectAsync(Factory, TestTokens.EventManager);
        await using var door = await ConnectAsync(Factory, TestTokens.DoorStaff);

        var attendee = scenario.Attendee();
        var orderId = await scenario.PlaceAsync(attendee, eventId, typeId, 2);
        await scenario.PayAsync(attendee, orderId);

        foreach (var client in new[] { admin, manager, door })
        {
            var paid = await client.WaitForAsync("availability", where: m => m.Payload.GetProperty("ticketTypes")[0].GetProperty("sold").GetInt32() == 2);
            var figures = paid[0].Payload.GetProperty("ticketTypes")[0];
            (figures.GetProperty("ticketTypeId").GetGuid(), figures.GetProperty("held").GetInt32(), figures.GetProperty("available").GetInt32()).ShouldBe((typeId, 0, 98));
            paid[0].Payload.GetProperty("eventId").GetGuid().ShouldBe(eventId);
        }

        foreach (var client in new[] { admin, manager })
        {
            var orders = (await client.WaitForAsync("orders", where: m => m.Text("change") == "paid" && m.Payload.GetProperty("orderId").GetGuid() == orderId))[0];
            (orders.Payload.GetProperty("orderId").GetGuid(), orders.Payload.GetProperty("ticketCount").GetInt32()).ShouldBe((orderId, 2));
        }

        await BarrierAsync(Factory, TestData.OrganizerA, admin, manager, door);
        door.Of("orders").ShouldBeEmpty();
        door.Of("event-changes").ShouldBeEmpty();
    }

    [Fact]
    public async Task An_admit_gives_the_new_count_to_all_three_roles_and_a_refused_scan_gives_nothing()
    {
        using var scenario = Scenario(Factory);
        var (eventId, typeId) = await scenario.ArrangeLiveAsync(100);
        var attendee = scenario.Attendee();
        var orderId = await scenario.PlaceAsync(attendee, eventId, typeId, 2);
        await scenario.PayAsync(attendee, orderId);
        var codes = await NotificationTestSupport.TicketCodesAsync(Factory, orderId);
        await using var admin = await ConnectAsync(Factory, TestTokens.OrganizerAdmin);
        await using var manager = await ConnectAsync(Factory, TestTokens.EventManager);
        await using var door = await ConnectAsync(Factory, TestTokens.DoorStaff);

        (await scenario.CheckInResponseAsync(eventId, codes[0])).StatusCode.ShouldBe(HttpStatusCode.Created);

        foreach (var client in new[] { admin, manager, door })
        {
            var admitted = await client.WaitForAsync("check-ins", where: m => m.Payload.GetProperty("admitted").GetInt32() == 1);
            admitted[0].Payload.GetProperty("eventId").GetGuid().ShouldBe(eventId);
        }

        // The same ticket again, and a code nobody has, are refused: nothing is recorded and nothing is pushed.
        (await scenario.CheckInResponseAsync(eventId, codes[0])).IsSuccessStatusCode.ShouldBeFalse();
        (await scenario.CheckInResponseAsync(eventId, "NOPE-NOPE-NOPE")).IsSuccessStatusCode.ShouldBeFalse();
        await Factory.WaitUntilOutboxDrainedAsync();
        await BarrierAsync(Factory, TestData.OrganizerA, admin, manager, door);

        foreach (var client in new[] { admin, manager, door })
        {
            client.Of("check-ins").Count.ShouldBe(1);
        }

        (await scenario.CheckInResponseAsync(eventId, codes[1])).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await door.WaitForAsync("check-ins", where: m => m.Payload.GetProperty("admitted").GetInt32() == 2)).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task An_event_change_reaches_only_holders_of_events_write()
    {
        var eventId = await TestData.InsertEventAsync(Factory.ConnectionString, title: "Before");
        await using var admin = await ConnectAsync(Factory, TestTokens.OrganizerAdmin);
        await using var manager = await ConnectAsync(Factory, TestTokens.EventManager);
        await using var door = await ConnectAsync(Factory, TestTokens.DoorStaff);

        var current = (await ReadJsonAsync(await Client.GetAsync($"/api/v1/events/{eventId}")))["data"]!;
        var response = await Client.PutAsJsonAsync($"/api/v1/events/{eventId}", new
        {
            title = "After",
            startsAt = current["startsAt"]!.GetValue<DateTimeOffset>(),
            endsAt = current["endsAt"]!.GetValue<DateTimeOffset>(),
            version = current["version"]!.GetValue<long>(),
        });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        foreach (var client in new[] { admin, manager })
        {
            var changed = (await client.WaitForAsync("event-changes"))[0];
            changed.Payload.GetProperty("eventId").GetGuid().ShouldBe(eventId);
            changed.Payload.GetProperty("kinds").EnumerateArray().Select(k => k.GetString()).ShouldBe(["title"]);
        }

        await BarrierAsync(Factory, TestData.OrganizerA, admin, manager, door);
        door.Of("event-changes").ShouldBeEmpty();
    }

    [Fact]
    public async Task Connected_is_sent_on_every_reconnect_and_resync_after_dropped_updates()
    {
        await using var client = await ConnectAsync(Factory, TestTokens.OrganizerAdmin);
        await client.ReconnectAsync();
        await client.WaitForAsync("connected", 2);

        Factory.Services.GetRequiredService<LiveCoalescer>().OweResync(TestData.OrganizerA);

        var resync = (await client.WaitForAsync("resync"))[0];
        resync.Text("asOf").ShouldNotBeNull();
    }

    [Fact]
    public async Task No_payload_of_any_kind_holds_a_forbidden_field_or_a_buyer_detail()
    {
        using var scenario = Scenario(Factory);
        var (eventId, typeId) = await scenario.ArrangeLiveAsync(100);
        await using var admin = await ConnectAsync(Factory, TestTokens.OrganizerAdmin);
        var attendee = scenario.Attendee();
        var orderId = await scenario.PlaceAsync(attendee, eventId, typeId, 2);
        await scenario.PayAsync(attendee, orderId);
        var code = (await NotificationTestSupport.TicketCodesAsync(Factory, orderId))[0];
        (await scenario.CheckInResponseAsync(eventId, code)).StatusCode.ShouldBe(HttpStatusCode.Created);
        var current = (await ReadJsonAsync(await Client.GetAsync($"/api/v1/events/{eventId}")))["data"]!;
        (await Client.PutAsJsonAsync($"/api/v1/events/{eventId}", new
        {
            title = "Renamed Concert",
            startsAt = current["startsAt"]!.GetValue<DateTimeOffset>(),
            endsAt = current["endsAt"]!.GetValue<DateTimeOffset>(),
            version = current["version"]!.GetValue<long>(),
        })).StatusCode.ShouldBe(HttpStatusCode.OK);
        await admin.WaitForAsync("event-changes");
        await admin.WaitForAsync("check-ins");
        await admin.WaitForAsync("orders", where: m => m.Text("change") == "paid");
        await Factory.WaitUntilOutboxDrainedAsync();
        await BarrierAsync(Factory, TestData.OrganizerA, admin);

        admin.Messages.Select(m => m.Method).Distinct().Order().ShouldBe(["availability", "check-ins", "connected", "event-changes", "orders", "resync"]);
        foreach (var message in admin.Messages)
        {
            foreach (var name in PropertyNames(message.Payload))
            {
                AllowedNames.ShouldContain(name, $"'{message.Method}' carries the unexpected field '{name}'");
            }

            var raw = message.Payload.GetRawText();
            raw.ShouldNotContain(code);
            raw.ShouldNotContain(NotificationTestSupport.BuyerEmail);
            System.Text.RegularExpressions.Regex.Replace(raw, "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", string.Empty).ShouldNotContain("Ada");
            raw.ShouldNotContain("Renamed");
        }
    }

    [Fact]
    public async Task Nothing_the_client_sends_is_read_a_group_a_tenant_or_an_event_identifier()
    {
        using var scenario = Scenario(Factory);
        var (eventB, typeB) = await scenario.ArrangeOnSaleAsync(100, TestData.OrganizerB);
        var tenantB = TestData.OrganizerB.ToString();

        // An organizer A subscriber that asks for B in the URL, and a B subscriber.
        var asking = LiveClient.For(Factory, Token(TestTokens.OrganizerAdmin), $"?tenantId={tenantB}&tenant_id={tenantB}&group=t:{tenantB}:orders&eventId={eventB}");
        await asking.ConnectAsync();
        await using var _ = asking;
        await asking.WaitForAsync("connected");
        await using var adminB = await ConnectAsync(Factory, TestTokens.OrganizerAdmin, TestData.OrganizerB, "b-admin");

        // It also cannot call anything: the hub has no method to join a group or to ask for a tenant.
        await Should.ThrowAsync<HubException>(() => asking.InvokeAsync("AddToGroup", $"t:{tenantB}:orders"));
        await Should.ThrowAsync<HubException>(() => asking.InvokeAsync("Subscribe", tenantB));
        await Should.ThrowAsync<HubException>(() => asking.InvokeAsync("OnConnectedAsync"));

        var buyer = scenario.Attendee(1, TestData.OrganizerB);
        var order = await scenario.PlaceAsync(buyer, eventB, typeB, 1);
        await scenario.PayAsync(buyer, order);

        (await adminB.WaitForAsync("orders", where: m => m.Text("change") == "paid")).ShouldNotBeEmpty();
        await Factory.WaitUntilOutboxDrainedAsync();
        await BarrierAsync(Factory, TestData.OrganizerA, asking);
        await BarrierAsync(Factory, TestData.OrganizerB, adminB);
        asking.Messages.Select(m => m.Method).Where(m => m is not ("connected" or "resync")).ShouldBeEmpty();
    }

    private static IEnumerable<string> PropertyNames(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    yield return property.Name;
                    foreach (var inner in PropertyNames(property.Value))
                    {
                        yield return inner;
                    }
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    foreach (var inner in PropertyNames(item))
                    {
                        yield return inner;
                    }
                }

                break;
        }
    }
}
