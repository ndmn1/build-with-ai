using System.Net;
using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Orders;

/// <summary>
/// FR-304, SC-301 (T026, research R55): however many attendees race for the last tickets, exactly the available number is
/// sold or held, and every loser gets the "not enough tickets" 400, never a 409 or a 500. Each attempt is its own attendee.
/// </summary>
public sealed class PurchaseConcurrencyTests(ApiFactory factory) : OrderTestBase(factory)
{
    /// <summary>
    /// A 200-way race leaves about a hundred idle pooled connections, which is PostgreSQL's default connection limit; release
    /// them so the tests that run next (the migration tests open their own) are not starved.
    /// </summary>
    public override ValueTask DisposeAsync()
    {
        Npgsql.NpgsqlConnection.ClearAllPools();
        return base.DisposeAsync();
    }

    [Fact]
    public async Task Us1_3_fifty_attendees_race_for_ten_tickets_and_exactly_ten_win()
    {
        var (eventId, ticketTypeId) = await ArrangeOnSaleAsync(quantity: 10);

        var statuses = await RaceAsync(eventId, ticketTypeId, attempts: 50, firstAttendee: 0);

        statuses.Count(s => s.Status == HttpStatusCode.Created).ShouldBe(10);
        statuses.Where(s => s.Status != HttpStatusCode.Created).ShouldAllBe(s => s.Status == HttpStatusCode.BadRequest && s.Type!.EndsWith("/not-enough-tickets", StringComparison.Ordinal));
        (await OrderTestHelpers.ReadTicketCountsAsync(Factory.ConnectionString, ticketTypeId, DateTimeOffset.UtcNow)).ShouldBe((0, 10));
        (await AvailableAsync(eventId, ticketTypeId)).ShouldBe(0);
    }

    [Fact]
    public async Task Sc_301_two_hundred_attempts_for_the_last_fifty_tickets_repeated_fifty_times_never_oversell()
    {
        for (var repetition = 0; repetition < 50; repetition++)
        {
            var eventId = await InsertEventAsync();
            var ticketTypeId = await InsertTicketTypeAsync(eventId, quantity: 250);

            // 200 of the 250 are already taken: 150 sold, 50 held.
            await OrderTestHelpers.InsertOrderAsync(Factory.ConnectionString, TestData.OrganizerA, eventId, "earlier", "paid", [new OrderTestHelpers.LineSpec(ticketTypeId, 150)]);
            await OrderTestHelpers.InsertOrderAsync(Factory.ConnectionString, TestData.OrganizerA, eventId, "earlier", "awaiting_payment", [new OrderTestHelpers.LineSpec(ticketTypeId, 50)]);

            var statuses = await RaceAsync(eventId, ticketTypeId, attempts: 200, firstAttendee: repetition * 1000);

            var summary = string.Join(", ", statuses.GroupBy(s => $"{(int)s.Status} {s.Type}").Select(g => $"{g.Count()} x {g.Key}"));
            statuses.Count(s => s.Status == HttpStatusCode.Created).ShouldBe(50, $"repetition {repetition}: {summary}");
            statuses.Where(s => s.Status != HttpStatusCode.Created)
                .ShouldAllBe(s => s.Status == HttpStatusCode.BadRequest && s.Type!.EndsWith("/not-enough-tickets", StringComparison.Ordinal), $"repetition {repetition}");
            var (sold, held) = await OrderTestHelpers.ReadTicketCountsAsync(Factory.ConnectionString, ticketTypeId, DateTimeOffset.UtcNow);
            (sold + held).ShouldBe(250, $"repetition {repetition}");
        }
    }

    [Fact]
    public async Task Two_orders_over_overlapping_ticket_types_in_opposite_line_order_never_deadlock()
    {
        var eventId = await InsertEventAsync();
        var a = await InsertTicketTypeAsync(eventId, quantity: 1000, name: "A");
        var b = await InsertTicketTypeAsync(eventId, quantity: 1000, name: "B");

        var tasks = Enumerable.Range(0, 40).Select(i =>
        {
            var lines = i % 2 == 0 ? new[] { (a, 1), (b, 1) } : [(b, 1), (a, 1)];
            return PostAsync(Attendee(5000 + i), MyOrders, PlaceBody(eventId, lines));
        });
        var responses = await Task.WhenAll(tasks);

        responses.ShouldAllBe(r => r.StatusCode == HttpStatusCode.Created);
        (await AvailableAsync(eventId, a)).ShouldBe(960);
        (await AvailableAsync(eventId, b)).ShouldBe(960);
    }

    private async Task<List<(HttpStatusCode Status, string? Type)>> RaceAsync(Guid eventId, Guid ticketTypeId, int attempts, int firstAttendee)
    {
        var clients = Enumerable.Range(firstAttendee, attempts).Select(n => Attendee(n)).ToList();
        using var start = new SemaphoreSlim(0);
        var tasks = clients.Select(async client =>
        {
            await start.WaitAsync();
            var response = await PostAsync(client, MyOrders, PlaceBody(eventId, (ticketTypeId, 1)));
            var text = await response.Content.ReadAsStringAsync();
            var type = response.StatusCode == HttpStatusCode.Created ? null : JsonNode.Parse(text)?["type"]?.GetValue<string>();
            return (response.StatusCode, type);
        }).ToList();
        start.Release(attempts);
        return [.. await Task.WhenAll(tasks)];
    }
}
