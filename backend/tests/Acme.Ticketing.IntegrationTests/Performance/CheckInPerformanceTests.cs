using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Npgsql;

namespace Acme.Ticketing.IntegrationTests.Performance;

/// <summary>
/// SC-503 (research R94): with 5 000 tickets issued for one event and 20 scanners at once, p95 of a mix of admits and refusals
/// stays under 1 s on a developer machine. Excluded from CI (shared runners vary); run with
/// <c>dotnet test --filter "Category=Performance"</c>.
/// </summary>
[Trait("Category", "Performance")]
public sealed class CheckInPerformanceTests(ApiFactory factory) : CheckInTestBase(factory)
{
    private const int TicketCount = 5_000;
    private const int Scanners = 20;
    private static readonly TimeSpan Target = TimeSpan.FromSeconds(1);

    public override ValueTask DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        return base.DisposeAsync();
    }

    [Fact]
    public async Task Twenty_scanners_admitting_and_refusing_across_five_thousand_tickets_have_a_p95_under_one_second()
    {
        var eventId = await InsertLiveEventAsync();
        var typeId = await InsertTicketTypeAsync(eventId, quantity: 100_000);
        var tickets = new List<IssuedTicket>();
        for (var batch = 0; batch < TicketCount / 500; batch++)
        {
            tickets.AddRange(await IssueTicketsAsync(eventId, typeId, 500));
        }

        var voided = await IssueTicketAsync(eventId, typeId, orderStatus: "refunded");

        // Each ticket is scanned once to admit it; every fifth scan is repeated (already checked in) and every tenth is a void ticket.
        var work = new ConcurrentQueue<(string Code, HttpStatusCode Expected)>();
        for (var i = 0; i < tickets.Count; i++)
        {
            work.Enqueue((tickets[i].Code, HttpStatusCode.Created));
            if (i % 5 == 0)
            {
                work.Enqueue((tickets[i].Code, HttpStatusCode.UnprocessableEntity));
            }

            if (i % 10 == 0)
            {
                work.Enqueue((voided.Code, HttpStatusCode.UnprocessableEntity));
            }
        }

        var times = new ConcurrentBag<TimeSpan>();
        var scanners = Enumerable.Range(0, Scanners).Select(n => Task.Run(async () =>
        {
            var door = DoorStaff($"door-{n}");
            while (work.TryDequeue(out var item))
            {
                var stopwatch = Stopwatch.StartNew();
                using var response = await CheckInAsync(door, eventId, item.Code);
                await response.Content.ReadAsByteArrayAsync();
                stopwatch.Stop();
                // Repeats of a code queued right behind its admit may run first on another scanner; either outcome is a valid answer.
                response.StatusCode.ShouldBeOneOf(HttpStatusCode.Created, HttpStatusCode.UnprocessableEntity);
                times.Add(stopwatch.Elapsed);
            }
        }));
        await Task.WhenAll(scanners);

        var ordered = times.Order().ToList();
        var p95 = ordered[(int)Math.Ceiling(ordered.Count * 0.95) - 1];
        TestContext.Current.TestOutputHelper?.WriteLine($"SC-503 with {TicketCount} tickets and {Scanners} scanners: {ordered.Count} requests, p95 = {p95.TotalMilliseconds:F1} ms");
        p95.ShouldBeLessThan(Target);
        (await CheckInRowsAsync()).ShouldBe(TicketCount);
    }
}
