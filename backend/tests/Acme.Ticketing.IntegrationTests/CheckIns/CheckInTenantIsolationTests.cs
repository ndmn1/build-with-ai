using System.Net;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.CheckIns;

/// <summary>SC-504, spec scenario 5, FR-515, FR-521: organizer A can neither see nor touch organizer B's events, tickets or check-ins.</summary>
public sealed class CheckInTenantIsolationTests(ApiFactory factory) : CheckInTestBase(factory)
{
    private static readonly DateTimeOffset At = new(2026, 12, 5, 18, 0, 0, TimeSpan.Zero);

    private async Task<(Guid EventId, IssuedTicket Ticket)> ArrangeOrganizerBAsync()
    {
        var eventId = await InsertLiveEventAsync(TestData.OrganizerB, "B Festival");
        var typeId = await InsertTicketTypeAsync(eventId, tenantId: TestData.OrganizerB);
        return (eventId, await IssueTicketAsync(eventId, typeId, TestData.OrganizerB));
    }

    private async Task<string> BodyOfAsync(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        return StableProblemText(await ReadJsonAsync(response));
    }

    [Fact]
    public async Task Check_in_list_attendance_and_lookup_on_foreign_events_answer_like_unknown_ones()
    {
        var (foreignEvent, foreignTicket) = await ArrangeOrganizerBAsync();
        var (_, _, own) = await ArrangeTicketAsync();
        var door = DoorStaff();
        var unknown = Guid.NewGuid();

        var checkIn = await BodyOfAsync(await CheckInAsync(door, foreignEvent, own.Code));
        var checkInUnknown = await BodyOfAsync(await CheckInAsync(door, unknown, own.Code));
        var list = await BodyOfAsync(await door.GetAsync(CheckInsRoute(foreignEvent)));
        var listUnknown = await BodyOfAsync(await door.GetAsync(CheckInsRoute(unknown)));
        var attendance = await BodyOfAsync(await door.GetAsync(AttendanceRoute(foreignEvent)));
        var attendanceUnknown = await BodyOfAsync(await door.GetAsync(AttendanceRoute(unknown)));
        var lookup = await BodyOfAsync(await LookupAsync(door, foreignEvent, own.Code));
        var lookupUnknown = await BodyOfAsync(await LookupAsync(door, unknown, own.Code));

        checkIn.ShouldBe(checkInUnknown.Replace(unknown.ToString(), foreignEvent.ToString(), StringComparison.Ordinal));
        list.ShouldBe(listUnknown.Replace(unknown.ToString(), foreignEvent.ToString(), StringComparison.Ordinal));
        attendance.ShouldBe(attendanceUnknown.Replace(unknown.ToString(), foreignEvent.ToString(), StringComparison.Ordinal));
        lookup.ShouldBe(lookupUnknown.Replace(unknown.ToString(), foreignEvent.ToString(), StringComparison.Ordinal));
        foreignTicket.Code.ShouldNotBeNullOrEmpty();
        (await CheckInRowsAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Checking_in_organizer_Bs_ticket_records_nothing_and_looks_like_an_unknown_code()
    {
        var (eventId, _, _) = await ArrangeTicketAsync();
        var (_, foreign) = await ArrangeOrganizerBAsync();
        var door = DoorStaff();

        var foreignBody = await BodyOfAsync(await CheckInAsync(door, eventId, foreign.Code));
        var unknownBody = await BodyOfAsync(await CheckInAsync(door, eventId, "01HZX3K9M2Q7V8W4R6T5Y0B1CD"));

        foreignBody.ShouldBe(unknownBody);
        (await CheckInRowsAsync()).ShouldBe(0);
        (await CheckInAuditRecordsAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Lists_and_counts_never_include_the_other_organizers_rows()
    {
        var (eventId, typeId, own) = await ArrangeTicketAsync();
        var (foreignEvent, foreignTicket) = await ArrangeOrganizerBAsync();
        await InsertCheckInAsync(eventId, own, At);
        await InsertCheckInAsync(foreignEvent, foreignTicket, At, tenantId: TestData.OrganizerB, staffId: "b-door");

        var own1 = await ReadJsonAsync(await DoorStaff().GetAsync(CheckInsRoute(eventId)));
        var attendance = await ReadJsonAsync(await DoorStaff().GetAsync(AttendanceRoute(eventId)));
        var theirs = await ReadJsonAsync(await OtherOrganizerAdmin().GetAsync(CheckInsRoute(foreignEvent)));
        var theirAttendance = await ReadJsonAsync(await OtherOrganizerAdmin().GetAsync(AttendanceRoute(foreignEvent)));

        own1["data"]!.AsArray().Count.ShouldBe(1);
        own1.ToJsonString().ShouldNotContain("b-door");
        attendance["data"]!["issued"]!.GetValue<int>().ShouldBe(1);
        attendance["data"]!["checkedIn"]!.GetValue<int>().ShouldBe(1);
        theirs["data"]!.AsArray().Count.ShouldBe(1);
        theirs["data"]![0]!["staffId"]!.GetValue<string>().ShouldBe("b-door");
        theirAttendance["data"]!["issued"]!.GetValue<int>().ShouldBe(1);
        typeId.ShouldNotBe(Guid.Empty);
    }

    [Fact]
    public async Task Organizer_B_can_check_in_its_own_ticket_while_A_cannot()
    {
        var (foreignEvent, foreignTicket) = await ArrangeOrganizerBAsync();
        var doorB = DoorStaff("door-b", "Bea Door", TestData.OrganizerB);

        var data = await AdmitAsync(doorB, foreignEvent, foreignTicket.Code);

        data["eventTitle"]!.GetValue<string>().ShouldBe("B Festival");
        (await OrderTestHelpers.ScalarAsync<Guid>(Factory.ConnectionString, "SELECT tenant_id FROM check_ins")).ShouldBe(TestData.OrganizerB);
    }
}
