using System.Net;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Acme.Ticketing.IntegrationTests.CheckIns;

/// <summary>
/// FR-503 and the "open for check-in" rule: check-in opens a set time before the event starts and closes a set time after it
/// ends, both edges inclusive, judged by the server clock (never the client's), with the settings <c>CheckIn:*Minutes</c>.
/// The clock only moves forward, so each test walks through the edges in order.
/// </summary>
public sealed class CheckInPeriodTests(ApiFactory factory) : CheckInTestBase(factory)
{
    private const string ProblemBase = "https://api.acme-ticketing.example/problems/";

    private static ApiFactory TimedFactory(FakeTimeProvider clock, IReadOnlyDictionary<string, string?>? settings = null) =>
        new(new ApiFactoryOptions { ConfigureServices = s => s.AddSingleton<TimeProvider>(clock), Settings = settings ?? new Dictionary<string, string?>() });

    /// <summary>Now, cut to the microseconds the database keeps, so an edge compared with a stored time is exact.</summary>
    private static DateTimeOffset Now()
    {
        var now = DateTimeOffset.UtcNow;
        return new DateTimeOffset(now.Ticks - (now.Ticks % 10), TimeSpan.Zero);
    }

    /// <summary>The check-ins of one event: a second host also seeds sample check-ins of its own, so count only this event's.</summary>
    private Task<long> RowsOfAsync(Guid eventId) =>
        OrderTestHelpers.ScalarAsync<long>(Factory.ConnectionString, $"SELECT count(*) FROM check_ins WHERE event_id = '{eventId}'");
    private async Task<(Guid EventId, IReadOnlyList<IssuedTicket> Tickets)> ArrangeAsync(DateTimeOffset startsAt, DateTimeOffset endsAt, int tickets)
    {
        var eventId = await InsertEventAsync(startsAt: startsAt, endsAt: endsAt);
        var typeId = await InsertTicketTypeAsync(eventId);
        return (eventId, await IssueTicketsAsync(eventId, typeId, tickets));
    }

    [Fact]
    public async Task With_the_default_240_minutes_both_edges_are_inclusive_and_one_second_outside_is_refused()
    {
        var t0 = Now();
        var clock = new FakeTimeProvider(t0);
        await using var timed = TimedFactory(clock);
        using var door = timed.CreateClient(TestTokens.DoorStaffUser("door-1", null, "Dana Door"));
        var start = t0.AddHours(10);
        var end = t0.AddHours(12);
        var (eventId, tickets) = await ArrangeAsync(start, end, 4);
        var opens = start.AddMinutes(-240);
        var closes = end.AddMinutes(240);

        clock.SetUtcNow(opens.AddSeconds(-1));
        var early = await CheckInAsync(door, eventId, tickets[0].Code);
        clock.SetUtcNow(opens);
        var atOpen = await CheckInAsync(door, eventId, tickets[0].Code);
        clock.SetUtcNow(closes);
        var atClose = await CheckInAsync(door, eventId, tickets[1].Code);
        clock.SetUtcNow(closes.AddSeconds(1));
        var late = await CheckInAsync(door, eventId, tickets[2].Code);

        early.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var problem = await ReadJsonAsync(early);
        problem["type"]!.GetValue<string>().ShouldBe($"{ProblemBase}check-in-not-open");
        problem["opensAt"]!.GetValue<DateTimeOffset>().ShouldBe(opens, TimeSpan.FromMilliseconds(1));
        problem["closesAt"]!.GetValue<DateTimeOffset>().ShouldBe(closes, TimeSpan.FromMilliseconds(1));
        atOpen.StatusCode.ShouldBe(HttpStatusCode.Created, await atOpen.Content.ReadAsStringAsync());
        (await ReadJsonAsync(atOpen))["data"]!["checkedInAt"]!.GetValue<DateTimeOffset>().ShouldBe(opens, TimeSpan.FromMilliseconds(1));
        atClose.StatusCode.ShouldBe(HttpStatusCode.Created, await atClose.Content.ReadAsStringAsync());
        late.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await ReadJsonAsync(late))["type"]!.GetValue<string>().ShouldBe($"{ProblemBase}check-in-not-open");
        (await RowsOfAsync(eventId)).ShouldBe(2);
    }

    [Fact]
    public async Task A_zero_minute_setting_opens_at_the_start_and_closes_at_the_end()
    {
        var t0 = Now();
        var clock = new FakeTimeProvider(t0);
        await using var timed = TimedFactory(
            clock,
            new Dictionary<string, string?> { ["CheckIn:OpenBeforeStartMinutes"] = "0", ["CheckIn:CloseAfterEndMinutes"] = "0" });
        using var door = timed.CreateClient(TestTokens.DoorStaffUser("door-1", null, "Dana Door"));
        var start = t0.AddHours(2);
        var end = t0.AddHours(3);
        var (eventId, tickets) = await ArrangeAsync(start, end, 3);

        clock.SetUtcNow(start.AddSeconds(-1));
        var before = await CheckInAsync(door, eventId, tickets[0].Code);
        clock.SetUtcNow(start);
        var atStart = await CheckInAsync(door, eventId, tickets[0].Code);
        clock.SetUtcNow(end);
        var atEnd = await CheckInAsync(door, eventId, tickets[1].Code);
        clock.SetUtcNow(end.AddSeconds(1));
        var after = await CheckInAsync(door, eventId, tickets[2].Code);

        before.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        atStart.StatusCode.ShouldBe(HttpStatusCode.Created);
        atEnd.StatusCode.ShouldBe(HttpStatusCode.Created);
        after.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Custom_minutes_move_the_edges()
    {
        var t0 = Now();
        var clock = new FakeTimeProvider(t0);
        await using var timed = TimedFactory(
            clock,
            new Dictionary<string, string?> { ["CheckIn:OpenBeforeStartMinutes"] = "30", ["CheckIn:CloseAfterEndMinutes"] = "15" });
        using var door = timed.CreateClient(TestTokens.DoorStaffUser("door-1", null, "Dana Door"));
        var start = t0.AddHours(2);
        var end = t0.AddHours(3);
        var (eventId, tickets) = await ArrangeAsync(start, end, 3);

        clock.SetUtcNow(start.AddMinutes(-31));
        var tooEarly = await CheckInAsync(door, eventId, tickets[0].Code);
        clock.SetUtcNow(start.AddMinutes(-29));
        var open = await CheckInAsync(door, eventId, tickets[0].Code);
        clock.SetUtcNow(end.AddMinutes(16));
        var tooLate = await CheckInAsync(door, eventId, tickets[1].Code);

        tooEarly.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        open.StatusCode.ShouldBe(HttpStatusCode.Created);
        tooLate.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task The_clients_own_clock_and_date_header_are_ignored()
    {
        var t0 = Now();
        var clock = new FakeTimeProvider(t0);
        await using var timed = TimedFactory(clock);
        using var door = timed.CreateClient(TestTokens.DoorStaffUser("door-1", null, "Dana Door"));
        var (eventId, tickets) = await ArrangeAsync(t0.AddDays(2), t0.AddDays(2).AddHours(2), 1);

        using var request = new HttpRequestMessage(HttpMethod.Post, CheckInsRoute(eventId))
        {
            Content = System.Net.Http.Json.JsonContent.Create(new { ticketCode = tickets[0].Code }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        request.Headers.Date = t0.AddDays(2).AddMinutes(30);
        var response = await door.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await ReadJsonAsync(response))["type"]!.GetValue<string>().ShouldBe($"{ProblemBase}check-in-not-open");
        (await RowsOfAsync(eventId)).ShouldBe(0);
    }

    [Fact]
    public async Task A_check_in_is_stamped_with_the_server_clock()
    {
        var t0 = Now();
        var clock = new FakeTimeProvider(t0);
        await using var timed = TimedFactory(clock);
        using var door = timed.CreateClient(TestTokens.DoorStaffUser("door-1", null, "Dana Door"));
        var (eventId, tickets) = await ArrangeAsync(t0.AddHours(-1), t0.AddHours(2), 1);
        var stamp = t0.AddMinutes(7);
        clock.SetUtcNow(stamp);

        var response = await CheckInAsync(door, eventId, tickets[0].Code);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await ReadJsonAsync(response))["data"]!["checkedInAt"]!.GetValue<DateTimeOffset>().ShouldBe(stamp, TimeSpan.FromMilliseconds(1));
    }
}
