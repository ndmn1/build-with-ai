using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.TicketTypes;

/// <summary>
/// SC-203, FR-216, clarification Q3 (research R40, R50): capacity-relevant writes that race never leave an event
/// offering more tickets than its venue holds, and the loser always gets the capacity validation error of its own
/// operation (400), never 409 or 500. Each scenario runs 50 times on fresh rows.
/// </summary>
public sealed class CapacityConcurrencyTests(ApiFactory factory) : TicketTypeTestBase(factory)
{
    private const int Repetitions = 50;

    [Fact]
    public async Task Two_creates_that_together_exceed_the_capacity_give_one_201_and_one_capacity_error()
    {
        for (var i = 0; i < Repetitions; i++)
        {
            var venue = await InsertVenueAsync(capacity: 100, name: $"Race venue a{i}");
            var eventId = await InsertEventAsync(venue);

            var results = await RaceAsync(
                () => Client.PostAsJsonAsync(Route(eventId), Body(name: "First", quantity: 60)),
                () => Client.PostAsJsonAsync(Route(eventId), Body(name: "Second", quantity: 60)));

            results.Select(r => r.Status).Order().ToArray().ShouldBe([HttpStatusCode.Created, HttpStatusCode.BadRequest], $"repetition {i}");
            var refused = results.Single(r => r.Status == HttpStatusCode.BadRequest);
            Error(refused.Body, "quantity").ShouldBe(
                "The venue holds 100 tickets and this event already offers 60; this change would offer 120.", $"repetition {i}");
            await ShouldBeWithinCapacityAsync(eventId, i);
        }
    }

    [Fact]
    public async Task A_create_racing_a_capacity_decrease_never_overfills_the_venue()
    {
        for (var i = 0; i < Repetitions; i++)
        {
            var name = $"Race venue b{i}";
            var venue = await InsertVenueAsync(capacity: 100, name: name);
            var eventId = await InsertEventAsync(venue);
            await InsertTicketTypeAsync(eventId, name: "Existing", quantity: 50);

            var results = await RaceAsync(
                () => Client.PostAsJsonAsync(Route(eventId), Body(name: "New", quantity: 40)),
                () => Client.PutAsJsonAsync($"/api/v1/venues/{venue}", VenueBody(name, capacity: 80, version: 1)));

            var create = results[0];
            var decrease = results[1];
            new[] { (HttpStatusCode.Created, HttpStatusCode.BadRequest), (HttpStatusCode.BadRequest, HttpStatusCode.OK) }.ShouldContain(
                (create.Status, decrease.Status),
                $"repetition {i}: create {create.Body} / decrease {decrease.Body}");
            if (create.Status == HttpStatusCode.BadRequest)
            {
                Error(create.Body, "quantity").ShouldBe(
                    "The venue holds 80 tickets and this event already offers 50; this change would offer 90.", $"repetition {i}");
            }
            else
            {
                Error(decrease.Body, "capacity").ShouldBe(
                    "1 event(s) at this venue offer more tickets than the new capacity.", $"repetition {i}");
            }

            await ShouldBeWithinCapacityAsync(eventId, i);
        }
    }

    [Fact]
    public async Task A_venue_move_racing_a_quantity_increase_never_overfills_the_new_venue()
    {
        var start = new DateTimeOffset(DateTimeOffset.UtcNow.AddDays(30).UtcDateTime.Date, TimeSpan.Zero);
        for (var i = 0; i < Repetitions; i++)
        {
            var large = await InsertVenueAsync(capacity: 1000, name: $"Race large c{i}");
            var small = await InsertVenueAsync(capacity: 100, name: $"Race small c{i}");
            var eventId = await InsertEventAsync(large, startsAt: start, endsAt: start.AddHours(2));
            var ticketType = await InsertTicketTypeAsync(eventId, quantity: 80);

            var results = await RaceAsync(
                () => Client.PutAsJsonAsync($"/api/v1/events/{eventId}", new
                {
                    title = "Inserted event",
                    startsAt = start,
                    endsAt = start.AddHours(2),
                    venueId = small,
                    version = 1,
                }),
                () => Client.PutAsJsonAsync(Route(eventId, ticketType), Body(quantity: 150, version: 1)));

            var move = results[0];
            var increase = results[1];
            new[] { (HttpStatusCode.OK, HttpStatusCode.BadRequest), (HttpStatusCode.BadRequest, HttpStatusCode.OK) }.ShouldContain(
                (move.Status, increase.Status),
                $"repetition {i}: move {move.Body} / increase {increase.Body}");
            if (move.Status == HttpStatusCode.BadRequest)
            {
                Error(move.Body, "venueId").ShouldBe("The event offers 150 tickets but the venue holds 100.", $"repetition {i}");
            }
            else
            {
                Error(increase.Body, "quantity").ShouldBe(
                    "The venue holds 100 tickets and this event already offers 0; this change would offer 150.", $"repetition {i}");
            }

            await ShouldBeWithinCapacityAsync(eventId, i);
        }
    }

    /// <summary>Starts both requests together and returns their status and body, in the order given.</summary>
    private static async Task<(HttpStatusCode Status, string Body)[]> RaceAsync(
        Func<Task<HttpResponseMessage>> first,
        Func<Task<HttpResponseMessage>> second)
    {
        using var gate = new SemaphoreSlim(0, 2);

        async Task<(HttpStatusCode, string)> RunAsync(Func<Task<HttpResponseMessage>> send)
        {
            await gate.WaitAsync();
            using var response = await send();
            return (response.StatusCode, await response.Content.ReadAsStringAsync());
        }

        var tasks = new[] { Task.Run(() => RunAsync(first)), Task.Run(() => RunAsync(second)) };
        gate.Release(2);
        return await Task.WhenAll(tasks);
    }

    private static string Error(string body, string field) =>
        JsonNode.Parse(body)!["errors"]![field]![0]!.GetValue<string>();

    private async Task ShouldBeWithinCapacityAsync(Guid eventId, int repetition)
    {
        var venueId = await TestData.ReadEventVenueIdAsync(Factory.ConnectionString, eventId);
        var capacity = (await TestData.ReadVenueAsync(Factory.ConnectionString, venueId!.Value))!.Value.Capacity;
        var offered = await TestData.ReadTicketsOfferedAsync(Factory.ConnectionString, eventId);
        offered.ShouldBeLessThanOrEqualTo(capacity, $"repetition {repetition}");
    }
}
