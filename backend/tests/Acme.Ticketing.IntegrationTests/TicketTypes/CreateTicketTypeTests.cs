using System.Net;
using System.Net.Http.Json;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Acme.Ticketing.IntegrationTests.TicketTypes;

/// <summary>US3-1, US3-3 to US3-7, US3-12, FR-212–FR-217, FR-219 (contracts/ticket-types-api.md "Create").</summary>
public sealed class CreateTicketTypeTests(ApiFactory factory) : TicketTypeTestBase(factory)
{
    [Fact]
    public async Task A_valid_ticket_type_is_created_with_a_location_and_normalized_price_and_currency()
    {
        var venue = await InsertVenueAsync(capacity: 500);
        var eventId = await InsertEventAsync(venue);
        var eventBefore = await TestData.ReadEventAsync(Factory.ConnectionString, eventId);

        var response = await Client.PostAsJsonAsync(Route(eventId), Body(price: 25m, currency: "eur", quantity: 300, description: "Standing area."));

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var data = (await ReadJsonAsync(response))["data"]!;
        var id = data["id"]!.GetValue<Guid>();
        response.Headers.Location!.ToString().ShouldEndWith($"/api/v1/events/{eventId}/ticket-types/{id}");
        data["eventId"]!.GetValue<Guid>().ShouldBe(eventId);
        data["name"]!.GetValue<string>().ShouldBe("General admission");
        data["description"]!.GetValue<string>().ShouldBe("Standing area.");
        NumberText(data["price"]!).ShouldBe("25.00");
        data["currency"]!.GetValue<string>().ShouldBe("EUR");
        data["quantity"]!.GetValue<int>().ShouldBe(300);
        data["version"]!.GetValue<long>().ShouldBe(1);
        data["createdBy"]!.GetValue<string>().ShouldBe(DefaultUserId);
        data.ToJsonString().ShouldNotContain("tenant", Case.Insensitive);

        var eventAfter = await TestData.ReadEventAsync(Factory.ConnectionString, eventId);
        eventAfter!.Version.ShouldBe(eventBefore!.Version);
        eventAfter.UpdatedAt.ShouldBe(eventBefore.UpdatedAt);
    }

    [Theory]
    [InlineData("10.500", "EUR", "10.50")]
    [InlineData("1500", "JPY", "1500")]
    [InlineData("1500.0", "JPY", "1500")]
    [InlineData("1.5", "KWD", "1.500")]
    [InlineData("0", "EUR", "0.00")]
    public async Task The_price_is_returned_with_the_currencys_decimal_places(string price, string currency, string expected)
    {
        var eventId = await InsertEventAsync();

        var data = await CreateTicketTypeAsync(eventId, Body(price: decimal.Parse(price, System.Globalization.CultureInfo.InvariantCulture), currency: currency));

        NumberText(data["price"]!).ShouldBe(expected);
        (await TestData.ReadTicketTypeAsync(Factory.ConnectionString, data["id"]!.GetValue<Guid>()))!.Value.Price.ShouldBe(expected);
    }

    [Theory]
    [InlineData("10.005", "EUR", "EUR prices can have at most 2 decimal places.")]
    [InlineData("10.5", "JPY", "JPY prices can't have decimal places.")]
    [InlineData("-1", "EUR", "Price must be between 0 and 1000000.")]
    [InlineData("1000000.01", "EUR", "Price must be between 0 and 1000000.")]
    public async Task A_price_out_of_range_or_with_too_many_decimals_is_refused(string price, string currency, string message)
    {
        var eventId = await InsertEventAsync();

        var response = await Client.PostAsJsonAsync(Route(eventId), Body(price: decimal.Parse(price, System.Globalization.CultureInfo.InvariantCulture), currency: currency));

        (await FieldErrorAsync(response, "price")).ShouldBe(message);
        (await TestData.CountRowsAsync(Factory.ConnectionString, "ticket_types")).ShouldBe(0);
    }

    [Fact]
    public async Task Each_invalid_field_gets_its_own_error_key()
    {
        var eventId = await InsertEventAsync();

        var response = await Client.PostAsJsonAsync(Route(eventId), new
        {
            name = "  ",
            description = new string('d', 1001),
            currency = "XXX",
            quantity = 0,
            salesStartsAt = DateTimeOffset.UtcNow.AddDays(2),
            salesEndsAt = DateTimeOffset.UtcNow.AddDays(1),
        });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var errors = (await ReadJsonAsync(response))["errors"]!.AsObject().Select(e => e.Key).ToList();
        errors.ShouldBe(["name", "description", "currency", "price", "quantity", "salesEndsAt"], ignoreOrder: true);
    }

    [Fact]
    public async Task The_venue_capacity_cannot_be_exceeded_and_the_message_gives_the_numbers()
    {
        var venue = await InsertVenueAsync(capacity: 500);
        var eventId = await InsertEventAsync(venue);
        await InsertTicketTypeAsync(eventId, quantity: 400);

        var response = await Client.PostAsJsonAsync(Route(eventId), Body(name: "VIP", quantity: 150));

        (await FieldErrorAsync(response, "quantity"))
            .ShouldBe("The venue holds 500 tickets and this event already offers 400; this change would offer 550.");
        (await TestData.ReadTicketsOfferedAsync(Factory.ConnectionString, eventId)).ShouldBe(400);
    }

    [Fact]
    public async Task Filling_the_venue_exactly_is_allowed()
    {
        var venue = await InsertVenueAsync(capacity: 500);
        var eventId = await InsertEventAsync(venue);
        await InsertTicketTypeAsync(eventId, quantity: 400);

        await CreateTicketTypeAsync(eventId, Body(name: "VIP", quantity: 100));

        (await TestData.ReadTicketsOfferedAsync(Factory.ConnectionString, eventId)).ShouldBe(500);
    }

    [Fact]
    public async Task An_event_without_a_venue_has_no_capacity_limit()
    {
        var eventId = await InsertEventAsync();

        await CreateTicketTypeAsync(eventId, Body(name: "A", quantity: 1_000_000));
        await CreateTicketTypeAsync(eventId, Body(name: "B", quantity: 1_000_000));

        (await TestData.ReadTicketsOfferedAsync(Factory.ConnectionString, eventId)).ShouldBe(2_000_000);
    }

    [Fact]
    public async Task All_ticket_types_of_an_event_use_one_currency()
    {
        var eventId = await InsertEventAsync();
        await InsertTicketTypeAsync(eventId, currency: "EUR");

        var response = await Client.PostAsJsonAsync(Route(eventId), Body(name: "VIP", currency: "USD"));

        (await FieldErrorAsync(response, "currency")).ShouldBe("All ticket types of this event use EUR.");
    }

    [Theory]
    [InlineData("XXX")]
    [InlineData("XTS")]
    [InlineData("EURO")]
    [InlineData("")]
    public async Task An_unknown_currency_is_refused(string currency)
    {
        var eventId = await InsertEventAsync();

        var response = await Client.PostAsJsonAsync(Route(eventId), Body(currency: currency));

        (await FieldErrorAsync(response, "currency")).ShouldBe("Currency must be an ISO 4217 code, for example EUR.");
    }

    [Fact]
    public async Task Sales_may_not_end_after_the_event_ends()
    {
        var start = DateTimeOffset.UtcNow.AddDays(20);
        var eventId = await InsertEventAsync(startsAt: start, endsAt: start.AddHours(2));

        var response = await Client.PostAsJsonAsync(Route(eventId), Body(salesEndsAt: start.AddHours(3)));

        (await FieldErrorAsync(response, "salesEndsAt")).ShouldBe("Sales end can't be after the event ends.");
    }

    [Fact]
    public async Task Sales_may_end_exactly_when_the_event_ends()
    {
        var start = new DateTimeOffset(DateTimeOffset.UtcNow.AddDays(20).UtcDateTime.Date, TimeSpan.Zero);
        var eventId = await InsertEventAsync(startsAt: start, endsAt: start.AddHours(2));

        var data = await CreateTicketTypeAsync(eventId, Body(salesEndsAt: start.AddHours(2).ToOffset(TimeSpan.FromHours(1))));

        data["salesEndsAt"]!.GetValue<DateTimeOffset>().ShouldBe(start.AddHours(2));
    }

    [Fact]
    public async Task A_sales_start_alone_must_be_before_the_event_ends()
    {
        var start = DateTimeOffset.UtcNow.AddDays(20);
        var eventId = await InsertEventAsync(startsAt: start, endsAt: start.AddHours(2));

        var response = await Client.PostAsJsonAsync(Route(eventId), Body(salesStartsAt: start.AddHours(2)));

        (await FieldErrorAsync(response, "salesStartsAt")).ShouldBe("Sales start must be before the event ends.");
    }

    [Fact]
    public async Task Sales_must_end_after_they_start()
    {
        var eventId = await InsertEventAsync();
        var salesStart = DateTimeOffset.UtcNow.AddDays(5);

        var response = await Client.PostAsJsonAsync(Route(eventId), Body(salesStartsAt: salesStart, salesEndsAt: salesStart));

        (await FieldErrorAsync(response, "salesEndsAt")).ShouldBe("Sales end must be after sales start.");
    }

    [Fact]
    public async Task A_sales_time_without_an_offset_is_refused()
    {
        var eventId = await InsertEventAsync();

        var response = await Client.PostAsJsonAsync(Route(eventId), new
        {
            name = "No offset",
            price = 10,
            currency = "EUR",
            quantity = 10,
            salesEndsAt = "2030-01-01T00:00:00",
        });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await TestData.CountRowsAsync(Factory.ConnectionString, "ticket_types")).ShouldBe(0);
    }

    [Fact]
    public async Task A_name_already_used_in_the_event_ignoring_case_and_spaces_is_a_conflict()
    {
        var eventId = await InsertEventAsync();
        await CreateTicketTypeAsync(eventId, Body(name: "General admission"));

        var response = await Client.PostAsJsonAsync(Route(eventId), Body(name: " general ADMISSION "));

        (await ConflictDetailAsync(response)).ShouldBe(DuplicateNameMessage);
        (await TestData.CountRowsAsync(Factory.ConnectionString, "ticket_types")).ShouldBe(1);
    }

    [Fact]
    public async Task The_same_name_on_another_event_is_allowed()
    {
        var first = await InsertEventAsync();
        var second = await InsertEventAsync();
        await CreateTicketTypeAsync(first, Body(name: "VIP"));

        var data = await CreateTicketTypeAsync(second, Body(name: "VIP"));

        data["eventId"]!.GetValue<Guid>().ShouldBe(second);
    }

    [Fact]
    public async Task An_ended_event_gets_no_new_ticket_types()
    {
        var eventId = await InsertEndedEventAsync();

        var response = await Client.PostAsJsonAsync(Route(eventId), Body());

        (await FieldErrorAsync(response, "eventId")).ShouldBe(EndedMessage);
        (await TestData.CountRowsAsync(Factory.ConnectionString, "ticket_types")).ShouldBe(0);
    }

    [Fact]
    public async Task Once_the_clock_passes_the_events_end_its_ticket_types_can_be_read_but_not_changed()
    {
        // US3-12 / FR-219 driven by the application's clock, not by inserting an event that has already ended.
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var clocked = new ApiFactory(new ApiFactoryOptions { ConfigureServices = s => s.AddSingleton<TimeProvider>(clock) });
        using var client = clocked.CreateClient(TestTokens.For(DefaultUserId, ApiFactory.DefaultTenantId, [TestTokens.OrganizerAdmin], DefaultDisplayName));
        await clocked.ResetDatabaseAsync();
        var start = clock.GetUtcNow().AddMinutes(1);
        var eventId = await TestData.InsertEventAsync(clocked.ConnectionString, startsAt: start, endsAt: start.AddMinutes(2));

        var created = await client.PostAsJsonAsync(Route(eventId), Body());
        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        var id = (await ReadJsonAsync(created))["data"]!["id"]!.GetValue<Guid>();

        clock.Advance(TimeSpan.FromMinutes(5));

        (await FieldErrorAsync(await client.PostAsJsonAsync(Route(eventId), Body(name: "VIP")), "eventId")).ShouldBe(EndedMessage);
        (await FieldErrorAsync(await client.PutAsJsonAsync(Route(eventId, id), Body(quantity: 50, version: 1)), "eventId")).ShouldBe(EndedMessage);
        (await FieldErrorAsync(await client.DeleteAsync(Route(eventId, id)), "eventId")).ShouldBe(EndedMessage);

        (await client.GetAsync(Route(eventId, id))).StatusCode.ShouldBe(HttpStatusCode.OK);
        var list = await client.GetAsync(Route(eventId));
        list.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ReadJsonAsync(list))["data"]!.AsArray().Select(t => t!["id"]!.GetValue<Guid>()).ShouldBe([id]);
        (await TestData.ReadTicketTypeAsync(clocked.ConnectionString, id)).ShouldBe((100, "25.00", 1L));
        (await TestData.CountRowsAsync(clocked.ConnectionString, "ticket_types")).ShouldBe(1);
    }

    [Fact]
    public async Task An_event_can_have_at_most_50_ticket_types()
    {
        var eventId = await InsertEventAsync();
        for (var i = 1; i <= 50; i++)
        {
            await InsertTicketTypeAsync(eventId, name: $"Type {i}", quantity: 1);
        }

        var response = await Client.PostAsJsonAsync(Route(eventId), Body(name: "Type 51", quantity: 1));

        (await FieldErrorAsync(response, "eventId")).ShouldBe("An event can have at most 50 ticket types.");
        (await TestData.CountRowsAsync(Factory.ConnectionString, "ticket_types")).ShouldBe(50);
    }

    [Fact]
    public async Task An_unknown_deleted_or_other_organizers_event_is_not_found()
    {
        var deleted = await TestData.InsertEventAsync(Factory.ConnectionString, isDeleted: true);
        var foreign = await InsertEventAsync(tenantId: TestData.OrganizerB);

        (await Client.PostAsJsonAsync(Route(Guid.CreateVersion7()), Body())).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Client.PostAsJsonAsync(Route(deleted), Body())).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Client.PostAsJsonAsync(Route(foreign), Body())).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await TestData.CountRowsAsync(Factory.ConnectionString, "ticket_types")).ShouldBe(0);
    }
}
