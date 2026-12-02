using System.Net;
using System.Net.Http.Json;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.TicketTypes;

/// <summary>US3-9, FR-215, FR-219 (contracts/ticket-types-api.md "Delete").</summary>
public sealed class DeleteTicketTypeTests(ApiFactory factory) : TicketTypeTestBase(factory)
{
    [Fact]
    public async Task Deleting_removes_the_ticket_type_and_its_tickets_from_the_offer()
    {
        var eventId = await InsertEventAsync();
        await InsertTicketTypeAsync(eventId, name: "General admission", quantity: 300);
        var vip = await InsertTicketTypeAsync(eventId, name: "VIP", quantity: 50);
        var eventBefore = await TestData.ReadEventAsync(Factory.ConnectionString, eventId);

        var response = await Client.DeleteAsync(Route(eventId, vip));

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await TestData.ReadTicketTypeAsync(Factory.ConnectionString, vip)).ShouldBeNull();
        var list = await ReadJsonAsync(await Client.GetAsync(Route(eventId)));
        list["meta"]!["ticketsOffered"]!.GetValue<long>().ShouldBe(300);
        (await Client.GetAsync(Route(eventId, vip))).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var eventAfter = await TestData.ReadEventAsync(Factory.ConnectionString, eventId);
        eventAfter!.Version.ShouldBe(eventBefore!.Version);
        eventAfter.UpdatedAt.ShouldBe(eventBefore.UpdatedAt);
    }

    [Fact]
    public async Task Deleting_again_is_not_found()
    {
        var eventId = await InsertEventAsync();
        var id = await InsertTicketTypeAsync(eventId);

        (await Client.DeleteAsync(Route(eventId, id))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Client.DeleteAsync(Route(eventId, id))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Deleting_the_last_ticket_type_frees_the_currency()
    {
        var eventId = await InsertEventAsync();
        var euro = await InsertTicketTypeAsync(eventId, currency: "EUR");

        (await Client.DeleteAsync(Route(eventId, euro))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var response = await Client.PostAsJsonAsync(Route(eventId), Body(currency: "USD"));

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task A_ticket_type_of_an_ended_event_cannot_be_deleted()
    {
        var eventId = await InsertEndedEventAsync();
        var id = await InsertTicketTypeAsync(eventId);

        var response = await Client.DeleteAsync(Route(eventId, id));

        (await FieldErrorAsync(response, "eventId")).ShouldBe(EndedMessage);
        (await TestData.ReadTicketTypeAsync(Factory.ConnectionString, id)).ShouldNotBeNull();
    }

    [Fact]
    public async Task An_unknown_ticket_type_one_of_another_event_or_of_another_organizer_is_not_found()
    {
        var eventA = await InsertEventAsync();
        var eventB = await InsertEventAsync();
        var ofA = await InsertTicketTypeAsync(eventA);
        var foreignEvent = await InsertEventAsync(tenantId: TestData.OrganizerB);
        var foreign = await InsertTicketTypeAsync(foreignEvent, tenantId: TestData.OrganizerB);

        (await Client.DeleteAsync(Route(eventA, Guid.CreateVersion7()))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Client.DeleteAsync(Route(eventB, ofA))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Client.DeleteAsync(Route(foreignEvent, foreign))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await TestData.CountRowsAsync(Factory.ConnectionString, "ticket_types")).ShouldBe(2);
    }
}
