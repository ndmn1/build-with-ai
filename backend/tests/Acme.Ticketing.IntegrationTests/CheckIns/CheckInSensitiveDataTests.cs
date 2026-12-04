using System.Net;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Acme.Ticketing.IntegrationTests.CheckIns;

/// <summary>
/// SC-507, FR-523: after the full check-in flows, the captured logs and every response contain no full ticket code (at most
/// its four-character prefix), no buyer name and no buyer email, also for refusals and replays.
/// </summary>
public sealed class CheckInSensitiveDataTests(ApiFactory factory) : CheckInTestBase(factory)
{
    private const string BuyerName = "Ada Attendee";
    private const string BuyerEmail = "ada@example.com";

    private static string Everything(Serilog.Events.LogEvent e) =>
        e.RenderMessage(System.Globalization.CultureInfo.InvariantCulture) + " " + string.Join(' ', e.Properties.Select(p => p.Key + "=" + p.Value)) + " " + e.Exception;

    [Fact]
    public async Task Logs_and_responses_of_the_full_flows_contain_no_full_code_no_buyer_name_and_no_buyer_email()
    {
        var eventId = await InsertLiveEventAsync();
        var typeId = await InsertTicketTypeAsync(eventId);
        var (_, tickets) = await BuyAsync(eventId, typeId, 3);
        var voided = await IssueTicketAsync(eventId, typeId, orderStatus: "refunded");
        var otherEvent = await InsertLiveEventAsync(title: "Other");
        var otherType = await InsertTicketTypeAsync(otherEvent);
        var other = await IssueTicketAsync(otherEvent, otherType);
        var closed = await InsertEventAsync(startsAt: DateTimeOffset.UtcNow.AddDays(30), endsAt: DateTimeOffset.UtcNow.AddDays(31));
        var door = DoorStaff();
        Factory.Logs.Clear();
        var bodies = new List<string>();

        async Task Collect(HttpResponseMessage response) => bodies.Add(await response.Content.ReadAsStringAsync());

        await Collect(await CheckInAsync(door, eventId, tickets[0].Code, "North door", "key-1"));
        await Collect(await CheckInAsync(door, eventId, tickets[0].Code, "North door", "key-1"));
        await Collect(await CheckInAsync(door, eventId, tickets[0].Code));
        await Collect(await CheckInAsync(door, eventId, voided.Code));
        await Collect(await CheckInAsync(door, eventId, other.Code));
        await Collect(await CheckInAsync(door, closed, tickets[1].Code));
        await Collect(await CheckInAsync(door, eventId, "0123456789ABCDEFGHJKMNPQRS"));
        await Collect(await CheckInAsync(door, eventId, tickets[1].Code.ToLowerInvariant()));
        await Collect(await LookupAsync(door, eventId, tickets[0].Code));
        await Collect(await LookupAsync(door, eventId, tickets[2].Code));
        await Collect(await door.GetAsync(CheckInsRoute(eventId)));
        await Collect(await door.GetAsync(AttendanceRoute(eventId)));
        await Task.Delay(300);

        var codes = tickets.Concat([voided, other]).Select(t => t.Code).ToList();
        var logs = Factory.Logs.Events.Select(Everything).ToList();
        logs.ShouldNotBeEmpty();
        foreach (var text in logs.Concat(bodies))
        {
            foreach (var code in codes)
            {
                text.ShouldNotContain(code, Case.Insensitive);
            }

            text.ShouldNotContain(BuyerName);
            text.ShouldNotContain(BuyerEmail);
        }

        // A refusal is still logged, with the masked prefix only.
        var prefix = tickets[0].Code[..4];
        logs.ShouldContain(l => l.Contains(prefix, StringComparison.Ordinal) && l.Contains("check-in", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_ticket_code_in_a_deliberately_logged_body_is_masked()
    {
        var (_, _, ticket) = await ArrangeTicketAsync();
        Factory.Logs.Clear();
        var logger = Factory.Services.GetRequiredService<ILoggerFactory>().CreateLogger("check-in-test");

        logger.LogInformation("Received {@Body}", new { TicketCode = ticket.Code, Gate = "North door" });
        await Task.Delay(100);

        var line = Factory.Logs.Events.Where(e => e.Properties.ContainsKey("Body")).Select(Everything).ShouldHaveSingleItem();
        line.ShouldNotContain(ticket.Code);
        line.ShouldContain("***");
        line.ShouldContain("North door");
    }

    [Fact]
    public async Task A_malformed_code_is_never_echoed_back_or_logged()
    {
        var (eventId, _, _) = await ArrangeTicketAsync();
        const string Junk = "SECRET-JUNK-VALUE-123";
        Factory.Logs.Clear();

        var response = await CheckInAsync(DoorStaff(), eventId, Junk);
        var lookup = await LookupAsync(DoorStaff(), eventId, Junk);
        await Task.Delay(300);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        lookup.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await response.Content.ReadAsStringAsync()).ShouldNotContain(Junk);
        (await lookup.Content.ReadAsStringAsync()).ShouldNotContain(Junk);
        Factory.Logs.Events.Select(Everything).ShouldAllBe(l => !l.Contains(Junk, StringComparison.Ordinal));
    }
}
