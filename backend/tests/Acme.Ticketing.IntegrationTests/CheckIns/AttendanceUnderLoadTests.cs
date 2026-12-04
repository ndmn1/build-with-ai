using System.Collections.Concurrent;
using System.Net;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Npgsql;

namespace Acme.Ticketing.IntegrationTests.CheckIns;

/// <summary>
/// SC-508 (T040): while tickets are being checked in in parallel, every attendance response agrees with itself
/// (issued = checked in + not yet, in total and per ticket type) because the three numbers come from one statement, and the
/// final numbers equal the check-in records.
/// </summary>
public sealed class AttendanceUnderLoadTests(ApiFactory factory) : CheckInTestBase(factory)
{
    private const int Tickets = 200;
    private const int Scanners = 20;

    public override ValueTask DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        return base.DisposeAsync();
    }

    [Fact]
    public async Task Every_poll_during_parallel_check_ins_is_consistent_and_the_end_state_matches_the_records()
    {
        var eventId = await InsertLiveEventAsync();
        var general = await InsertTicketTypeAsync(eventId, name: "General admission", quantity: 500);
        var vip = await InsertTicketTypeAsync(eventId, name: "VIP", quantity: 500);
        var tickets = (await IssueTicketsAsync(eventId, general, Tickets * 3 / 4))
            .Concat(await IssueTicketsAsync(eventId, vip, Tickets / 4, typeName: "VIP"))
            .ToList();
        var queue = new ConcurrentQueue<IssuedTicket>(tickets);
        var manager = EventManager();
        var polls = new List<(int Issued, int CheckedIn, int NotYet, bool TypesAgree)>();
        using var stop = new CancellationTokenSource();

        var poller = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                var response = await manager.GetAsync(AttendanceRoute(eventId));
                response.StatusCode.ShouldBe(HttpStatusCode.OK);
                var data = (await ReadJsonAsync(response))["data"]!;
                var types = data["ticketTypes"]!.AsArray();
                polls.Add((
                    data["issued"]!.GetValue<int>(),
                    data["checkedIn"]!.GetValue<int>(),
                    data["notYet"]!.GetValue<int>(),
                    types.All(t => t!["issued"]!.GetValue<int>() == t["checkedIn"]!.GetValue<int>() + t["notYet"]!.GetValue<int>())
                        && types.Sum(t => t!["checkedIn"]!.GetValue<int>()) == data["checkedIn"]!.GetValue<int>()));
            }
        });

        var scanners = Enumerable.Range(0, Scanners).Select(n => Task.Run(async () =>
        {
            var door = DoorStaff($"door-{n}");
            while (queue.TryDequeue(out var ticket))
            {
                (await CheckInAsync(door, eventId, ticket.Code)).StatusCode.ShouldBe(HttpStatusCode.Created);
            }
        }));
        await Task.WhenAll(scanners);
        stop.Cancel();
        await poller;

        polls.ShouldNotBeEmpty();
        polls.ShouldAllBe(p => p.Issued == Tickets && p.CheckedIn + p.NotYet == p.Issued && p.TypesAgree);
        polls.Select(p => p.CheckedIn).ShouldBe(polls.Select(p => p.CheckedIn).Order(), "the checked-in count never goes down");
        var final = (await ReadJsonAsync(await manager.GetAsync(AttendanceRoute(eventId))))["data"]!;
        final["checkedIn"]!.GetValue<int>().ShouldBe(Tickets);
        final["notYet"]!.GetValue<int>().ShouldBe(0);
        (await CheckInRowsAsync()).ShouldBe(Tickets);
    }
}
