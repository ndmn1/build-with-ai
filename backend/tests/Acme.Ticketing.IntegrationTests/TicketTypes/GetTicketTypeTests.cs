using System.Net;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.TicketTypes;

/// <summary>US3-10, US3-11, FR-213, FR-219 (contracts/ticket-types-api.md "Get").</summary>
public sealed class GetTicketTypeTests(ApiFactory factory) : TicketTypeTestBase(factory)
{
    [Fact]
    public async Task A_ticket_type_is_returned_with_every_field_and_no_organizer()
    {
        var eventId = await InsertEventAsync();
        var salesStart = new DateTimeOffset(DateTimeOffset.UtcNow.AddDays(2).UtcDateTime.Date, TimeSpan.Zero);
        var created = await CreateTicketTypeAsync(eventId, Body(
            name: "Early bird",
            description: "Limited.",
            price: 19.9m,
            quantity: 50,
            salesStartsAt: salesStart,
            salesEndsAt: salesStart.AddDays(3)));
        var id = created["id"]!.GetValue<Guid>();

        var response = await Client.GetAsync(Route(eventId, id));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var data = (await ReadJsonAsync(response))["data"]!;
        data.AsObject().Select(p => p.Key).ShouldBe(
            ["id", "eventId", "name", "description", "price", "currency", "quantity", "salesStartsAt", "salesEndsAt",
             "version", "createdAt", "createdBy", "updatedAt", "updatedBy", "ticketsSold", "ticketsHeld", "ticketsAvailable"],
            ignoreOrder: true);
        data["id"]!.GetValue<Guid>().ShouldBe(id);
        data["ticketsSold"]!.GetValue<int>().ShouldBe(0);
        data["ticketsHeld"]!.GetValue<int>().ShouldBe(0);
        data["ticketsAvailable"]!.GetValue<int>().ShouldBe(50);
        data["eventId"]!.GetValue<Guid>().ShouldBe(eventId);
        data["name"]!.GetValue<string>().ShouldBe("Early bird");
        data["description"]!.GetValue<string>().ShouldBe("Limited.");
        NumberText(data["price"]!).ShouldBe("19.90");
        data["currency"]!.GetValue<string>().ShouldBe("EUR");
        data["quantity"]!.GetValue<int>().ShouldBe(50);
        data["salesStartsAt"]!.GetValue<DateTimeOffset>().ShouldBe(salesStart);
        data["salesEndsAt"]!.GetValue<DateTimeOffset>().ShouldBe(salesStart.AddDays(3));
        data["version"]!.GetValue<long>().ShouldBe(1);
        data["createdAt"]!.GetValue<string>().ShouldEndWith("Z");
        data.ToJsonString().ShouldBe(created.ToJsonString());
    }

    [Fact]
    public async Task A_ticket_type_of_another_organizers_event_is_not_found()
    {
        var foreignEvent = await InsertEventAsync(tenantId: TestData.OrganizerB);
        var foreign = await InsertTicketTypeAsync(foreignEvent, tenantId: TestData.OrganizerB);

        (await Client.GetAsync(Route(foreignEvent, foreign))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_ticket_type_of_a_deleted_event_is_not_found()
    {
        var deleted = await TestData.InsertEventAsync(Factory.ConnectionString, isDeleted: true);
        var ticketType = await InsertTicketTypeAsync(deleted);

        (await Client.GetAsync(Route(deleted, ticketType))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_ticket_type_addressed_through_another_event_is_not_found()
    {
        var eventA = await InsertEventAsync();
        var eventB = await InsertEventAsync();
        var ofA = await InsertTicketTypeAsync(eventA);

        (await Client.GetAsync(Route(eventB, ofA))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Client.GetAsync(Route(eventA, ofA))).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task An_unknown_ticket_type_or_event_is_not_found()
    {
        var eventId = await InsertEventAsync();
        var ticketType = await InsertTicketTypeAsync(eventId);

        (await Client.GetAsync(Route(eventId, Guid.CreateVersion7()))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Client.GetAsync(Route(Guid.CreateVersion7(), ticketType))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Client.GetAsync($"{Route(eventId)}/not-a-guid")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_ticket_type_of_an_ended_event_can_still_be_read()
    {
        var ended = await InsertEndedEventAsync();
        var ticketType = await InsertTicketTypeAsync(ended);

        var response = await Client.GetAsync(Route(ended, ticketType));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ReadJsonAsync(response))["data"]!["id"]!.GetValue<Guid>().ShouldBe(ticketType);
    }
}
