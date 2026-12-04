using System.Net;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.CheckIns;

/// <summary>
/// User story 2 (spec scenarios 1 to 8), FR-507 to FR-511, SC-502: a check-in is safe to repeat. The same key replays the stored
/// answer (also a refusal), a new key is judged on the ticket alone, and two scanners never both succeed.
/// </summary>
public sealed class CheckInIdempotencyTests(ApiFactory factory) : CheckInTestBase(factory)
{
    private const string ProblemBase = "https://api.acme-ticketing.example/problems/";

    private Task<long> KeyRowsAsync(string key) =>
        OrderTestHelpers.ScalarAsync<long>(Factory.ConnectionString, $"SELECT count(*) FROM idempotency_records WHERE key = '{key}'");

    [Fact]
    public async Task Us2_1_the_same_key_and_body_replays_status_body_and_time_and_records_nothing_more()
    {
        var (eventId, _, ticket) = await ArrangeTicketAsync();
        var door = DoorStaff();
        var first = await CheckInAsync(door, eventId, ticket.Code, "North door", "key-a");
        var firstBody = await first.Content.ReadAsStringAsync();

        var second = await CheckInAsync(door, eventId, ticket.Code, "North door", "key-a");

        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        second.StatusCode.ShouldBe(HttpStatusCode.Created);
        second.Headers.GetValues("Idempotency-Replayed").ShouldBe(["true"]);
        first.Headers.Contains("Idempotency-Replayed").ShouldBeFalse();
        (await second.Content.ReadAsStringAsync()).ShouldBe(firstBody);
        (await CheckInRowsAsync()).ShouldBe(1);
        (await CheckInAuditRecordsAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task Us2_2_a_new_key_on_a_used_ticket_is_422_with_the_first_check_ins_details_and_leaves_it_unchanged()
    {
        var (eventId, _, ticket) = await ArrangeTicketAsync();
        var first = await AdmitAsync(DoorStaff("dana", "Dana Door"), eventId, ticket.Code, "North door");

        var response = await CheckInAsync(DoorStaff("sam", "Sam Scanner"), eventId, ticket.Code, "South door");

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var problem = await ReadJsonAsync(response);
        problem["type"]!.GetValue<string>().ShouldBe($"{ProblemBase}ticket-already-checked-in");
        problem["gate"]!.GetValue<string>().ShouldBe("North door");
        problem["staffName"]!.GetValue<string>().ShouldBe("Dana Door");
        problem["checkedInAt"]!.GetValue<DateTimeOffset>().ShouldBe(first["checkedInAt"]!.GetValue<DateTimeOffset>());
        (await CheckInRowsAsync()).ShouldBe(1);
        (await OrderTestHelpers.ScalarAsync<string>(Factory.ConnectionString, "SELECT staff_id FROM check_ins")).ShouldBe("dana");
    }

    [Fact]
    public async Task Us2_3_the_same_key_with_another_body_or_another_event_is_422_key_reused_and_records_nothing()
    {
        var (eventId, typeId, ticket) = await ArrangeTicketAsync();
        var other = await IssueTicketAsync(eventId, typeId);
        var door = DoorStaff();
        (await CheckInAsync(door, eventId, ticket.Code, key: "key-c")).StatusCode.ShouldBe(HttpStatusCode.Created);

        var otherBody = await CheckInAsync(door, eventId, other.Code, key: "key-c");
        var otherGate = await CheckInAsync(door, eventId, ticket.Code, gate: "East door", key: "key-c");
        var otherEvent = await CheckInAsync(door, await InsertLiveEventAsync(), ticket.Code, key: "key-c");

        foreach (var response in new[] { otherBody, otherGate, otherEvent })
        {
            response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await ReadJsonAsync(response))["type"]!.GetValue<string>().ShouldEndWith("/idempotency-key-reused");
        }

        (await CheckInRowsAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task Us2_4_two_identical_requests_at_once_give_one_check_in_and_the_other_a_replay_or_an_in_use_conflict()
    {
        var (eventId, _, ticket) = await ArrangeTicketAsync();
        var door = DoorStaff();

        var responses = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => CheckInAsync(door, eventId, ticket.Code, key: "key-race")));

        responses.Count(r => r.StatusCode == HttpStatusCode.Created).ShouldBeGreaterThanOrEqualTo(1);
        responses.ShouldAllBe(r => r.StatusCode == HttpStatusCode.Created || r.StatusCode == HttpStatusCode.Conflict);
        foreach (var conflict in responses.Where(r => r.StatusCode == HttpStatusCode.Conflict))
        {
            (await ReadJsonAsync(conflict))["type"]!.GetValue<string>().ShouldEndWith("/idempotency-key-in-use");
        }

        (await CheckInRowsAsync()).ShouldBe(1);
        (await CheckInAuditRecordsAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task Us2_5_two_scanners_with_different_keys_give_one_201_and_one_422()
    {
        var (eventId, _, ticket) = await ArrangeTicketAsync();
        var one = DoorStaff("door-1");
        var two = DoorStaff("door-2");

        var responses = await Task.WhenAll(CheckInAsync(one, eventId, ticket.Code), CheckInAsync(two, eventId, ticket.Code));

        responses.Count(r => r.StatusCode == HttpStatusCode.Created).ShouldBe(1);
        responses.Count(r => r.StatusCode == HttpStatusCode.UnprocessableEntity).ShouldBe(1);
        (await CheckInRowsAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task Us2_6_a_missing_or_blank_key_is_400_on_the_header_and_nothing_is_stored()
    {
        var (eventId, _, ticket) = await ArrangeTicketAsync();
        foreach (var key in new string?[] { null, "", "   " })
        {
            var request = new HttpRequestMessage(HttpMethod.Post, CheckInsRoute(eventId))
            {
                Content = System.Net.Http.Json.JsonContent.Create(new { ticketCode = ticket.Code }),
            };
            if (key is not null)
            {
                request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
            }

            var response = await DoorStaff().SendAsync(request);

            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await ReadJsonAsync(response))["errors"]!.AsObject().ContainsKey("Idempotency-Key").ShouldBeTrue();
        }

        (await CheckInRowsAsync()).ShouldBe(0);
        (await CountAsync("idempotency_records")).ShouldBe(0);
    }

    [Fact]
    public async Task Us2_7_a_refusal_replays_as_the_same_refusal_after_circumstances_change()
    {
        var closed = await InsertEventAsync(startsAt: DateTimeOffset.UtcNow.AddDays(30), endsAt: DateTimeOffset.UtcNow.AddDays(31));
        var typeId = await InsertTicketTypeAsync(closed);
        var ticket = await IssueTicketAsync(closed, typeId);
        var door = DoorStaff();
        var first = await CheckInAsync(door, closed, ticket.Code, key: "key-refused");
        first.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var firstProblem = await ReadJsonAsync(first);
        firstProblem["type"]!.GetValue<string>().ShouldBe($"{ProblemBase}check-in-not-open");

        await OrderTestHelpers.ExecuteAsync(
            Factory.ConnectionString,
            "UPDATE events SET starts_at = now() - interval '1 hour', ends_at = now() + interval '2 hours' WHERE id = @id",
            closed);
        var replay = await CheckInAsync(door, closed, ticket.Code, key: "key-refused");

        replay.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        replay.Headers.GetValues("Idempotency-Replayed").ShouldBe(["true"]);
        StableProblemText(await ReadJsonAsync(replay)).ShouldBe(StableProblemText(firstProblem));
        (await CheckInRowsAsync()).ShouldBe(0);
        (await CheckInAsync(door, closed, ticket.Code, key: "key-new")).StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task A_not_recognized_refusal_and_a_success_both_replay_after_the_event_is_deleted()
    {
        var (eventId, _, ticket) = await ArrangeTicketAsync();
        var door = DoorStaff();
        var unknown = await CheckInAsync(door, eventId, "01HZX3K9M2Q7V8W4R6T5Y0B1CD", key: "key-unknown");
        var created = await CheckInAsync(door, eventId, ticket.Code, key: "key-ok");
        await OrderTestHelpers.ExecuteAsync(Factory.ConnectionString, "UPDATE events SET is_deleted = true, deleted_at = now(), deleted_by = 'seed' WHERE id = @id", eventId);

        var unknownReplay = await CheckInAsync(door, eventId, "01HZX3K9M2Q7V8W4R6T5Y0B1CD", key: "key-unknown");
        var createdReplay = await CheckInAsync(door, eventId, ticket.Code, key: "key-ok");

        unknown.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        unknownReplay.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        unknownReplay.Headers.Contains("Idempotency-Replayed").ShouldBeTrue();
        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        createdReplay.StatusCode.ShouldBe(HttpStatusCode.Created);
        createdReplay.Headers.Contains("Idempotency-Replayed").ShouldBeTrue();
    }

    [Fact]
    public async Task Us2_8_the_same_key_by_two_staff_members_is_processed_twice_not_replayed()
    {
        var (eventId, typeId, ticket) = await ArrangeTicketAsync();
        var second = await IssueTicketAsync(eventId, typeId);

        var one = await CheckInAsync(DoorStaff("door-1"), eventId, ticket.Code, key: "shared-key");
        var two = await CheckInAsync(DoorStaff("door-2"), eventId, ticket.Code, key: "shared-key");
        var three = await CheckInAsync(DoorStaff("door-3"), eventId, second.Code, key: "shared-key");

        one.StatusCode.ShouldBe(HttpStatusCode.Created);
        two.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        two.Headers.Contains("Idempotency-Replayed").ShouldBeFalse();
        (await ReadJsonAsync(two))["type"]!.GetValue<string>().ShouldEndWith("/ticket-already-checked-in");
        three.StatusCode.ShouldBe(HttpStatusCode.Created);
        three.Headers.Contains("Idempotency-Replayed").ShouldBeFalse();
        (await CheckInRowsAsync()).ShouldBe(2);
    }

    [Fact]
    public async Task A_429_refusal_records_nothing_and_does_not_consume_its_key()
    {
        await using var limited = new ApiFactory(new ApiFactoryOptions
        {
            Settings = new Dictionary<string, string?>
            {
                ["RateLimiting:CheckIn:PermitLimit"] = "1",
                ["RateLimiting:CheckIn:WindowSeconds"] = "1",
            },
        });
        var (eventId, typeId, first) = await ArrangeTicketAsync();
        var second = await IssueTicketAsync(eventId, typeId);
        using var door = limited.CreateClient(TestTokens.DoorStaffUser("door-1", null, "Dana Door"));
        (await CheckInAsync(door, eventId, first.Code, key: "key-1")).StatusCode.ShouldBe(HttpStatusCode.Created);

        var refused = await CheckInAsync(door, eventId, second.Code, key: "key-429");

        refused.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        (await KeyRowsAsync("key-429")).ShouldBe(0);
        await Task.Delay(TimeSpan.FromSeconds(1.5));
        var retried = await CheckInAsync(door, eventId, second.Code, key: "key-429");
        retried.StatusCode.ShouldBe(HttpStatusCode.Created);
        retried.Headers.Contains("Idempotency-Replayed").ShouldBeFalse();
        // The second host seeds sample check-ins of its own, so count only this event's.
        (await OrderTestHelpers.ScalarAsync<long>(Factory.ConnectionString, $"SELECT count(*) FROM check_ins WHERE event_id = '{eventId}'")).ShouldBe(2);
    }
}
