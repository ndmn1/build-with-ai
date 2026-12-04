using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.CheckIns;

/// <summary>
/// User story 1 (spec scenarios 1 to 6), FR-501 to FR-505, FR-515, FR-517: door staff check a valid ticket in once, and every
/// refusal is plain and records nothing (contracts/check-ins-api.md).
/// </summary>
public sealed class CheckInTests(ApiFactory factory) : CheckInTestBase(factory)
{
    private const string ProblemBase = "https://api.acme-ticketing.example/problems/";

    [Fact]
    public async Task Us1_1_a_valid_ticket_is_admitted_with_201_the_documented_body_and_a_location_to_the_list()
    {
        var eventId = await InsertLiveEventAsync(title: "Spring Festival");
        var typeId = await InsertTicketTypeAsync(eventId, name: "General admission");
        var ticket = await IssueTicketAsync(eventId, typeId);
        var door = DoorStaff("dana", "Dana Door");
        var before = DateTimeOffset.UtcNow;

        var response = await CheckInAsync(door, eventId, ticket.Code, gate: "North door");

        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        response.Headers.Location!.AbsolutePath.ShouldBe($"/api/v1/events/{eventId}/check-ins");
        var json = await ReadJsonAsync(response);
        var data = json["data"]!;
        data["id"]!.GetValue<Guid>().ShouldNotBe(Guid.Empty);
        data["eventId"]!.GetValue<Guid>().ShouldBe(eventId);
        data["eventTitle"]!.GetValue<string>().ShouldBe("Spring Festival");
        data["ticketId"]!.GetValue<Guid>().ShouldBe(ticket.Id);
        data["ticketTypeName"]!.GetValue<string>().ShouldBe("General admission");
        data["gate"]!.GetValue<string>().ShouldBe("North door");
        data["staffName"]!.GetValue<string>().ShouldBe("Dana Door");
        data["checkedInAt"]!.GetValue<DateTimeOffset>().ShouldBeInRange(before.AddSeconds(-2), DateTimeOffset.UtcNow.AddSeconds(2));
        json["meta"]!.AsObject().ShouldBeEmpty();
        var text = json.ToJsonString();
        text.ShouldNotContain(ticket.Code);
        text.ShouldNotContain("Ada Attendee");
        text.ShouldNotContain("ada@example.com");
        text.ShouldNotContain("tenantId", Case.Insensitive);
        data.AsObject().Select(p => p.Key).ShouldBe(["id", "eventId", "eventTitle", "ticketId", "ticketTypeName", "checkedInAt", "gate", "staffName"], ignoreOrder: true);
    }

    [Fact]
    public async Task Us1_1_exactly_one_check_in_exists_with_the_right_event_ticket_staff_and_time_and_the_ticket_row_is_untouched()
    {
        var (eventId, typeId, ticket) = await ArrangeTicketAsync();
        var versionBefore = await OrderTestHelpers.ScalarAsync<long>(Factory.ConnectionString, "SELECT version FROM tickets WHERE id = @id", ticket.Id);

        await AdmitAsync(DoorStaff("dana", "Dana Door"), eventId, ticket.Code, "North door");

        (await CheckInRowsAsync()).ShouldBe(1);
        await using var connection = new Npgsql.NpgsqlConnection(Factory.ConnectionString);
        await connection.OpenAsync();
        await using var command = new Npgsql.NpgsqlCommand(
            "SELECT tenant_id, event_id, ticket_id, ticket_type_id, ticket_type_name, gate, staff_id, staff_name, created_by FROM check_ins", connection);
        await using var reader = await command.ExecuteReaderAsync();
        (await reader.ReadAsync()).ShouldBeTrue();
        reader.GetGuid(0).ShouldBe(TestData.OrganizerA);
        reader.GetGuid(1).ShouldBe(eventId);
        reader.GetGuid(2).ShouldBe(ticket.Id);
        reader.GetGuid(3).ShouldBe(typeId);
        reader.GetString(4).ShouldBe("General admission");
        reader.GetString(5).ShouldBe("North door");
        reader.GetString(6).ShouldBe("dana");
        reader.GetString(7).ShouldBe("Dana Door");
        reader.GetString(8).ShouldBe("dana");
        await reader.CloseAsync();
        (await OrderTestHelpers.ScalarAsync<long>(Factory.ConnectionString, "SELECT version FROM tickets WHERE id = @id", ticket.Id)).ShouldBe(versionBefore);
        (await OrderTestHelpers.ScalarAsync<string>(Factory.ConnectionString, "SELECT status FROM tickets WHERE id = @id", ticket.Id)).ShouldBe("valid");
    }

    [Fact]
    public async Task An_organizer_admin_can_check_in_too_and_the_staff_name_is_none_without_a_display_name()
    {
        var (eventId, _, ticket) = await ArrangeTicketAsync();
        var nameless = ClientWithToken(TestTokens.DoorStaffUser("nameless", displayName: null));

        var data = await AdmitAsync(nameless, eventId, ticket.Code);

        data["staffName"].ShouldBeNull();
        data["gate"].ShouldBeNull();
        var second = await IssueTicketAsync(eventId, await InsertTicketTypeAsync(eventId, name: "VIP"), typeName: "VIP");
        (await AdmitAsync(Client, eventId, second.Code))["staffName"]!.GetValue<string>().ShouldBe("Test Admin");
    }

    [Fact]
    public async Task Us1_2_a_void_ticket_is_refused_with_422_ticket_void_and_nothing_is_recorded()
    {
        var eventId = await InsertLiveEventAsync();
        var typeId = await InsertTicketTypeAsync(eventId);
        var ticket = await IssueTicketAsync(eventId, typeId, orderStatus: "refunded");

        var problem = await ProblemAsync(await CheckInAsync(DoorStaff(), eventId, ticket.Code), HttpStatusCode.UnprocessableEntity);

        problem["type"]!.GetValue<string>().ShouldBe(ProblemBase + "ticket-void");
        await AssertNothingRecordedAsync();
    }

    [Fact]
    public async Task Us1_3_malformed_unknown_and_another_organizers_codes_get_a_byte_identical_404()
    {
        var eventId = await InsertLiveEventAsync();
        var foreignEvent = await InsertLiveEventAsync(TestData.OrganizerB);
        var foreignType = await InsertTicketTypeAsync(foreignEvent, tenantId: TestData.OrganizerB);
        var foreign = await IssueTicketAsync(foreignEvent, foreignType, TestData.OrganizerB);
        var door = DoorStaff();

        var texts = new List<string>();
        foreach (var code in new[] { "garbage", "01HZX3K9M2Q7V8W4R6T5Y0B1CD", foreign.Code, new string('Z', 26), "   ", "0123456789-0123456789-012" })
        {
            var problem = await ProblemAsync(await CheckInAsync(door, eventId, code == "   " ? "x" : code), HttpStatusCode.NotFound);
            problem["type"]!.GetValue<string>().ShouldBe(ProblemBase + "ticket-code-not-recognized");
            texts.Add(StableProblemText(problem));
        }

        texts.Distinct().ShouldHaveSingleItem();
        await AssertNothingRecordedAsync();
    }

    [Fact]
    public async Task Us1_4_a_ticket_of_event_b_at_event_a_is_422_naming_event_b()
    {
        var eventA = await InsertLiveEventAsync(title: "Event A");
        var eventB = await InsertLiveEventAsync(title: "Event B");
        var typeB = await InsertTicketTypeAsync(eventB);
        var ticket = await IssueTicketAsync(eventB, typeB);

        var problem = await ProblemAsync(await CheckInAsync(DoorStaff(), eventA, ticket.Code), HttpStatusCode.UnprocessableEntity);

        problem["type"]!.GetValue<string>().ShouldBe(ProblemBase + "ticket-for-different-event");
        problem["ticketEventId"]!.GetValue<Guid>().ShouldBe(eventB);
        problem["ticketEventTitle"]!.GetValue<string>().ShouldBe("Event B");
        await AssertNothingRecordedAsync();
    }

    [Fact]
    public async Task Us1_5_a_deleted_event_is_422_check_in_not_open_with_event_deleted_and_no_period()
    {
        var eventId = await InsertLiveEventAsync();
        var typeId = await InsertTicketTypeAsync(eventId);
        var ticket = await IssueTicketAsync(eventId, typeId);
        await TestData.SoftDeleteAsync(Factory.ConnectionString, eventId);

        var problem = await ProblemAsync(await CheckInAsync(DoorStaff(), eventId, ticket.Code), HttpStatusCode.UnprocessableEntity);

        problem["type"]!.GetValue<string>().ShouldBe(ProblemBase + "check-in-not-open");
        problem["eventDeleted"]!.GetValue<bool>().ShouldBeTrue();
        problem["opensAt"].ShouldBeNull();
        problem["closesAt"].ShouldBeNull();
        await AssertNothingRecordedAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Us1_5_before_opens_at_and_after_closes_at_is_422_check_in_not_open_with_the_period(bool notStartedYet)
    {
        // The default period is 4 h either side: an event starting in 10 h (or ended 8 h ago) is outside it.
        var start = DateTimeOffset.UtcNow.AddHours(notStartedYet ? 10 : -10);
        var end = start.AddHours(2);
        var eventId = await InsertEventAsync(startsAt: start, endsAt: end);
        var typeId = await InsertTicketTypeAsync(eventId);
        var ticket = await IssueTicketAsync(eventId, typeId);

        var problem = await ProblemAsync(await CheckInAsync(DoorStaff(), eventId, ticket.Code), HttpStatusCode.UnprocessableEntity);

        problem["type"]!.GetValue<string>().ShouldBe(ProblemBase + "check-in-not-open");
        problem["eventDeleted"].ShouldBeNull();
        problem["opensAt"]!.GetValue<DateTimeOffset>().ShouldBe(start.AddHours(-4), TimeSpan.FromSeconds(1));
        problem["closesAt"]!.GetValue<DateTimeOffset>().ShouldBe(end.AddHours(4), TimeSpan.FromSeconds(1));
        await AssertNothingRecordedAsync();
    }

    [Fact]
    public async Task Us1_6_an_event_manager_and_an_attendee_are_403_and_no_token_is_401()
    {
        var (eventId, _, ticket) = await ArrangeTicketAsync();

        (await CheckInAsync(EventManager(), eventId, ticket.Code)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await CheckInAsync(Attendee(), eventId, ticket.Code)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await CheckInAsync(AnonymousClient, eventId, ticket.Code)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        await AssertNothingRecordedAsync();
    }

    [Fact]
    public async Task An_unknown_event_and_another_organizers_event_are_the_same_404_not_found()
    {
        var (_, _, ticket) = await ArrangeTicketAsync();
        var foreignEvent = await InsertLiveEventAsync(TestData.OrganizerB);
        var door = DoorStaff();

        var unknown = await ProblemAsync(await CheckInAsync(door, Guid.CreateVersion7(), ticket.Code), HttpStatusCode.NotFound);
        var foreign = await ProblemAsync(await CheckInAsync(door, foreignEvent, ticket.Code), HttpStatusCode.NotFound);

        unknown["type"]!.GetValue<string>().ShouldNotStartWith(ProblemBase);
        foreign["type"]!.GetValue<string>().ShouldBe(unknown["type"]!.GetValue<string>());
        unknown["title"]!.GetValue<string>().ShouldBe("Not Found");
        foreign["title"]!.GetValue<string>().ShouldBe("Not Found");
        unknown["status"]!.GetValue<int>().ShouldBe(404);
        foreign["status"]!.GetValue<int>().ShouldBe(404);
        await AssertNothingRecordedAsync();
    }

    [Fact]
    public async Task A_bad_code_for_another_organizers_event_answers_code_not_recognized_first()
    {
        var foreignEvent = await InsertLiveEventAsync(TestData.OrganizerB);

        var problem = await ProblemAsync(await CheckInAsync(DoorStaff(), foreignEvent, "garbage"), HttpStatusCode.NotFound);

        problem["type"]!.GetValue<string>().ShouldBe(ProblemBase + "ticket-code-not-recognized");
    }

    [Fact]
    public async Task The_gate_is_trimmed_blank_means_none_and_101_characters_is_400()
    {
        var eventId = await InsertLiveEventAsync();
        var typeId = await InsertTicketTypeAsync(eventId);
        var tickets = await IssueTicketsAsync(eventId, typeId, 4);
        var door = DoorStaff();

        (await AdmitAsync(door, eventId, tickets[0].Code, "  North door  "))["gate"]!.GetValue<string>().ShouldBe("North door");
        (await AdmitAsync(door, eventId, tickets[1].Code, "   "))["gate"].ShouldBeNull();
        (await AdmitAsync(door, eventId, tickets[2].Code, new string('g', 100)))["gate"]!.GetValue<string>().Length.ShouldBe(100);

        var tooLong = await CheckInAsync(door, eventId, tickets[3].Code, new string('g', 101));
        (await FieldErrorAsync(tooLong, "gate")).ShouldBe("Gate must be at most 100 characters.");
        (await CheckInRowsAsync()).ShouldBe(3);
    }

    [Fact]
    public async Task A_blank_or_missing_ticket_code_is_a_400_on_ticket_code()
    {
        var (eventId, _, _) = await ArrangeTicketAsync();
        var door = DoorStaff();

        (await FieldErrorAsync(await CheckInAsync(door, eventId, ""), "ticketCode")).ShouldBe("A ticket code is required.");
        (await FieldErrorAsync(await CheckInAsync(door, eventId, "   "), "ticketCode")).ShouldBe("A ticket code is required.");
        (await FieldErrorAsync(await CheckInAsync(door, eventId, null), "ticketCode")).ShouldBe("A ticket code is required.");
        var noBody = new HttpRequestMessage(HttpMethod.Post, CheckInsRoute(eventId)) { Content = JsonContent.Create(new { }) };
        noBody.Headers.Add("Idempotency-Key", "k-1");
        (await FieldErrorAsync(await door.SendAsync(noBody), "ticketCode")).ShouldBe("A ticket code is required.");
    }

    [Fact]
    public async Task Unknown_body_fields_are_ignored_and_the_tenant_and_staff_come_from_the_token()
    {
        var (eventId, _, ticket) = await ArrangeTicketAsync();
        var request = new HttpRequestMessage(HttpMethod.Post, CheckInsRoute(eventId))
        {
            Content = JsonContent.Create(new
            {
                ticketCode = ticket.Code,
                tenantId = TestData.OrganizerB,
                organizerId = TestData.OrganizerB,
                staffId = "someone-else",
                staffName = "Someone Else",
                checkedInAt = DateTimeOffset.UtcNow.AddDays(-9),
            }),
        };
        request.Headers.Add("Idempotency-Key", "k-ignored");

        var data = (await ReadJsonAsync(await DoorStaff("dana", "Dana Door").SendAsync(request)))["data"]!;

        data["staffName"]!.GetValue<string>().ShouldBe("Dana Door");
        data["checkedInAt"]!.GetValue<DateTimeOffset>().ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddMinutes(-5));
        (await OrderTestHelpers.ScalarAsync<string>(Factory.ConnectionString, "SELECT staff_id FROM check_ins")).ShouldBe("dana");
        (await OrderTestHelpers.ScalarAsync<Guid>(Factory.ConnectionString, "SELECT tenant_id FROM check_ins")).ShouldBe(TestData.OrganizerA);
    }

    [Fact]
    public async Task A_missing_idempotency_key_is_a_400_on_that_header_and_records_nothing()
    {
        var (eventId, _, ticket) = await ArrangeTicketAsync();

        var response = await DoorStaff().PostAsJsonAsync(CheckInsRoute(eventId), new { ticketCode = ticket.Code });

        (await FieldErrorAsync(response, "Idempotency-Key")).ShouldNotBeNullOrWhiteSpace();
        await AssertNothingRecordedAsync();
    }

    [Fact]
    public async Task A_ticket_code_in_lower_case_with_surrounding_spaces_and_crockford_aliases_is_admitted()
    {
        var (eventId, _, ticket) = await ArrangeTicketAsync();
        var sloppy = " " + ticket.Code.ToLowerInvariant().Replace('0', 'o').Replace('1', 'l') + " ";

        var data = await AdmitAsync(DoorStaff(), eventId, sloppy);

        data["ticketId"]!.GetValue<Guid>().ShouldBe(ticket.Id);
    }

    [Fact]
    public async Task A_refusal_names_a_trace_and_correlation_id_like_every_error()
    {
        var (eventId, _, _) = await ArrangeTicketAsync();

        var response = await CheckInAsync(DoorStaff(), eventId, "garbage");

        var problem = await ProblemAsync(response, HttpStatusCode.NotFound);
        problem["traceId"]!.GetValue<string>().ShouldNotBeNullOrWhiteSpace();
        problem["correlationId"]!.GetValue<string>().ShouldBe(CorrelationIdOf(response));
    }

    private async Task AssertNothingRecordedAsync()
    {
        (await CheckInRowsAsync()).ShouldBe(0);
        (await CheckInAuditRecordsAsync()).ShouldBe(0);
    }
}
