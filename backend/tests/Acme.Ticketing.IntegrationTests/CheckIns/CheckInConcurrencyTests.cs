using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Npgsql;

namespace Acme.Ticketing.IntegrationTests.CheckIns;

/// <summary>
/// SC-501, FR-506, research R83: however many scanners present the same ticket at the same moment, exactly one check-in is
/// recorded and exactly one request is told so; every other one gets "already checked in". A slow request for one ticket does
/// not hold up the others (the lock is per ticket row).
/// </summary>
public sealed class CheckInConcurrencyTests(ApiFactory factory) : CheckInTestBase(factory)
{
    private const int Tickets = 50;
    private const int ScansPerTicket = 100;
    private const int Rounds = 20;

    /// <summary>A race of thousands of requests leaves many idle pooled connections; release them for the tests that run next.</summary>
    public override ValueTask DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        return base.DisposeAsync();
    }

    [Fact]
    public async Task Sc_501_one_hundred_scans_of_each_of_fifty_tickets_repeated_twenty_times_admit_each_ticket_exactly_once()
    {
        var door = DoorStaff();
        for (var round = 0; round < Rounds; round++)
        {
            var eventId = await InsertLiveEventAsync();
            var typeId = await InsertTicketTypeAsync(eventId, quantity: 100);
            var tickets = await IssueTicketsAsync(eventId, typeId, Tickets);
            var results = new ConcurrentBag<(Guid TicketId, HttpStatusCode Status, string? Type)>();
            using var gate = new SemaphoreSlim(250);

            // Interleaved so that every ticket is contended at the same time as all the others.
            var attempts = Enumerable.Range(0, ScansPerTicket)
                .SelectMany(_ => tickets)
                .Select(async ticket =>
                {
                    await gate.WaitAsync();
                    try
                    {
                        using var response = await CheckInAsync(door, eventId, ticket.Code);
                        string? type = null;
                        if (response.StatusCode != HttpStatusCode.Created)
                        {
                            type = (await ReadJsonAsync(response))["type"]?.GetValue<string>();
                        }

                        results.Add((ticket.Id, response.StatusCode, type));
                    }
                    finally
                    {
                        gate.Release();
                    }
                });
            await Task.WhenAll(attempts);

            results.Count.ShouldBe(Tickets * ScansPerTicket, $"round {round}");
            foreach (var perTicket in results.GroupBy(r => r.TicketId))
            {
                perTicket.Count(r => r.Status == HttpStatusCode.Created).ShouldBe(1, $"round {round}, ticket {perTicket.Key}");
                perTicket.Where(r => r.Status != HttpStatusCode.Created)
                    .ShouldAllBe(r => r.Status == HttpStatusCode.UnprocessableEntity && r.Type!.EndsWith("/ticket-already-checked-in", StringComparison.Ordinal), $"round {round}");
            }

            (await OrderTestHelpers.ScalarAsync<long>(Factory.ConnectionString, $"SELECT count(*) FROM check_ins WHERE event_id = '{eventId}'")).ShouldBe(Tickets, $"round {round}");
            (await OrderTestHelpers.ScalarAsync<long>(Factory.ConnectionString, $"SELECT count(DISTINCT ticket_id) FROM check_ins WHERE event_id = '{eventId}'")).ShouldBe(Tickets, $"round {round}");
        }

        (await CheckInAuditRecordsAsync()).ShouldBe(Tickets * Rounds);
    }

    [Fact]
    public async Task A_check_in_held_up_on_one_ticket_does_not_delay_the_check_in_of_another()
    {
        var eventId = await InsertLiveEventAsync();
        var typeId = await InsertTicketTypeAsync(eventId);
        var tickets = await IssueTicketsAsync(eventId, typeId, 2);
        var door = DoorStaff();

        await using var blocker = new NpgsqlConnection(Factory.ConnectionString);
        await blocker.OpenAsync();
        await using var transaction = await blocker.BeginTransactionAsync();
        await using (var hold = new NpgsqlCommand("SELECT 1 FROM tickets WHERE id = @id FOR UPDATE", blocker, transaction))
        {
            hold.Parameters.AddWithValue("id", tickets[0].Id);
            await hold.ExecuteScalarAsync();
        }

        var stuck = CheckInAsync(door, eventId, tickets[0].Code);
        await Task.Delay(300);
        var other = await CheckInAsync(door, eventId, tickets[1].Code);

        other.StatusCode.ShouldBe(HttpStatusCode.Created);
        stuck.IsCompleted.ShouldBeFalse();
        await transaction.RollbackAsync();
        (await stuck).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await CheckInRowsAsync()).ShouldBe(2);
    }
}
