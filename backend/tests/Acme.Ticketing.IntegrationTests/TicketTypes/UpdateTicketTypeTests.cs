using System.Net;
using System.Net.Http.Json;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.TicketTypes;

/// <summary>US3-8, FR-213–FR-217, FR-219, DAT-04 (contracts/ticket-types-api.md "Update").</summary>
public sealed class UpdateTicketTypeTests(ApiFactory factory) : TicketTypeTestBase(factory)
{
    private const string StaleDetail = "The ticket type was changed by someone else. Fetch it again and retry.";

    [Fact]
    public async Task An_update_replaces_every_field_and_returns_a_new_version()
    {
        var eventId = await InsertEventAsync();
        var id = await InsertTicketTypeAsync(eventId, name: "General admission", quantity: 100);
        var eventBefore = await TestData.ReadEventAsync(Factory.ConnectionString, eventId);

        var response = await Client.PutAsJsonAsync(Route(eventId, id), Body(name: "  Standing ", price: 30m, quantity: 120, description: "Front area.", version: 1));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var data = (await ReadJsonAsync(response))["data"]!;
        data["name"]!.GetValue<string>().ShouldBe("Standing");
        data["description"]!.GetValue<string>().ShouldBe("Front area.");
        NumberText(data["price"]!).ShouldBe("30.00");
        data["quantity"]!.GetValue<int>().ShouldBe(120);
        data["version"]!.GetValue<long>().ShouldBe(2);
        var row = await TestData.ReadTicketTypeAsync(Factory.ConnectionString, id);
        row!.Value.ShouldBe((120, "30.00", 2L));

        var eventAfter = await TestData.ReadEventAsync(Factory.ConnectionString, eventId);
        eventAfter!.Version.ShouldBe(eventBefore!.Version);
        eventAfter.UpdatedAt.ShouldBe(eventBefore.UpdatedAt);
    }

    [Fact]
    public async Task An_update_that_changes_nothing_still_returns_a_new_version()
    {
        var eventId = await InsertEventAsync();
        var id = await InsertTicketTypeAsync(eventId, name: "General admission", price: 25.00m, quantity: 100);

        var response = await Client.PutAsJsonAsync(Route(eventId, id), Body(name: "General admission", price: 25m, quantity: 100, version: 1));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ReadJsonAsync(response))["data"]!["version"]!.GetValue<long>().ShouldBe(2);
    }

    [Fact]
    public async Task A_stale_version_is_a_conflict_and_changes_nothing()
    {
        var eventId = await InsertEventAsync();
        var id = await InsertTicketTypeAsync(eventId, quantity: 100);

        var response = await Client.PutAsJsonAsync(Route(eventId, id), Body(quantity: 5, version: 7));

        (await ConflictDetailAsync(response)).ShouldBe(StaleDetail);
        (await TestData.ReadTicketTypeAsync(Factory.ConnectionString, id))!.Value.ShouldBe((100, "25.00", 1L));
    }

    [Fact]
    public async Task A_stale_version_on_an_ended_event_is_a_conflict_not_a_validation_error()
    {
        var eventId = await InsertEndedEventAsync();
        var id = await InsertTicketTypeAsync(eventId);

        var response = await Client.PutAsJsonAsync(Route(eventId, id), Body(version: 3));

        (await ConflictDetailAsync(response)).ShouldBe(StaleDetail);
    }

    [Fact]
    public async Task A_missing_version_is_a_field_error()
    {
        var eventId = await InsertEventAsync();
        var id = await InsertTicketTypeAsync(eventId);

        var response = await Client.PutAsJsonAsync(Route(eventId, id), Body());

        (await FieldErrorAsync(response, "version")).ShouldBe("Version is required: send the version you last read.");
    }

    [Fact]
    public async Task Raising_the_quantity_over_the_venue_capacity_is_refused_with_the_numbers()
    {
        var venue = await InsertVenueAsync(capacity: 500);
        var eventId = await InsertEventAsync(venue);
        await InsertTicketTypeAsync(eventId, name: "General admission", quantity: 300);
        var vip = await InsertTicketTypeAsync(eventId, name: "VIP", quantity: 100);

        var response = await Client.PutAsJsonAsync(Route(eventId, vip), Body(name: "VIP", quantity: 250, version: 1));

        (await FieldErrorAsync(response, "quantity"))
            .ShouldBe("The venue holds 500 tickets and this event already offers 300; this change would offer 550.");
        (await TestData.ReadTicketTypeAsync(Factory.ConnectionString, vip))!.Value.Quantity.ShouldBe(100);
    }

    [Fact]
    public async Task The_edited_ticket_types_own_quantity_does_not_count_against_the_capacity()
    {
        var venue = await InsertVenueAsync(capacity: 500);
        var eventId = await InsertEventAsync(venue);
        var only = await InsertTicketTypeAsync(eventId, quantity: 400);

        var response = await Client.PutAsJsonAsync(Route(eventId, only), Body(quantity: 500, version: 1));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Renaming_onto_another_ticket_types_name_is_a_conflict()
    {
        var eventId = await InsertEventAsync();
        await InsertTicketTypeAsync(eventId, name: "VIP");
        var other = await InsertTicketTypeAsync(eventId, name: "General admission");

        var response = await Client.PutAsJsonAsync(Route(eventId, other), Body(name: "vip", version: 1));

        (await ConflictDetailAsync(response)).ShouldBe(DuplicateNameMessage);
    }

    [Fact]
    public async Task Keeping_the_own_name_in_another_case_is_allowed()
    {
        var eventId = await InsertEventAsync();
        var id = await InsertTicketTypeAsync(eventId, name: "VIP");

        var response = await Client.PutAsJsonAsync(Route(eventId, id), Body(name: "vip", version: 1));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Changing_the_currency_while_other_ticket_types_exist_is_refused()
    {
        var eventId = await InsertEventAsync();
        await InsertTicketTypeAsync(eventId, name: "General admission", currency: "EUR");
        var vip = await InsertTicketTypeAsync(eventId, name: "VIP", currency: "EUR");

        var response = await Client.PutAsJsonAsync(Route(eventId, vip), Body(name: "VIP", currency: "USD", version: 1));

        (await FieldErrorAsync(response, "currency")).ShouldBe("All ticket types of this event use EUR.");
    }

    [Fact]
    public async Task The_only_ticket_type_may_change_the_currency()
    {
        var eventId = await InsertEventAsync();
        var id = await InsertTicketTypeAsync(eventId, currency: "EUR");

        var response = await Client.PutAsJsonAsync(Route(eventId, id), Body(currency: "jpy", price: 3000m, version: 1));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var data = (await ReadJsonAsync(response))["data"]!;
        data["currency"]!.GetValue<string>().ShouldBe("JPY");
        NumberText(data["price"]!).ShouldBe("3000");
    }

    [Fact]
    public async Task A_ticket_type_of_an_ended_event_cannot_be_changed()
    {
        var eventId = await InsertEndedEventAsync();
        var id = await InsertTicketTypeAsync(eventId);

        var response = await Client.PutAsJsonAsync(Route(eventId, id), Body(quantity: 5, version: 1));

        (await FieldErrorAsync(response, "eventId")).ShouldBe(EndedMessage);
        (await TestData.ReadTicketTypeAsync(Factory.ConnectionString, id))!.Value.Version.ShouldBe(1);
    }

    [Fact]
    public async Task An_unknown_ticket_type_or_one_of_another_event_is_not_found()
    {
        var eventA = await InsertEventAsync();
        var eventB = await InsertEventAsync();
        var ofA = await InsertTicketTypeAsync(eventA);

        (await Client.PutAsJsonAsync(Route(eventA, Guid.CreateVersion7()), Body(version: 1))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Client.PutAsJsonAsync(Route(eventB, ofA), Body(version: 1))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await TestData.ReadTicketTypeAsync(Factory.ConnectionString, ofA))!.Value.Version.ShouldBe(1);
    }
}
