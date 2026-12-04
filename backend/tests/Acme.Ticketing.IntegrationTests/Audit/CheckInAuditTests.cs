using System.Net;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Audit;

/// <summary>
/// SC-506, SEC-07, FR-519: every successful check-in has exactly one audit record, written in the same transaction, with the
/// staff member as actor and no ticket code or buyer data; no refusal writes one.
/// </summary>
public sealed class CheckInAuditTests(ApiFactory factory) : CheckInTestBase(factory)
{
    [Fact]
    public async Task A_successful_check_in_has_exactly_one_record_with_the_staff_member_the_ids_and_the_gate_only()
    {
        var (eventId, _, ticket) = await ArrangeTicketAsync();
        var before = DateTimeOffset.UtcNow.AddSeconds(-1);
        using var request = new HttpRequestMessage(HttpMethod.Post, CheckInsRoute(eventId))
        {
            Content = System.Net.Http.Json.JsonContent.Create(new { ticketCode = ticket.Code, gate = "North door" }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        request.Headers.Add("X-Correlation-ID", "audit-check-in-1");

        var response = await DoorStaff("dana", "Dana Door").SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var checkInId = (await ReadJsonAsync(response))["data"]!["id"]!.GetValue<Guid>();
        var record = (await TestData.ReadAuditRecordsAsync(Factory.ConnectionString, checkInId)).ShouldHaveSingleItem();
        record.TenantId.ShouldBe(TestData.OrganizerA);
        record.ActorId.ShouldBe("dana");
        record.ActorName.ShouldBe("Dana Door");
        record.Action.ShouldBe("check-in.admitted");
        record.ItemType.ShouldBe("check-in");
        record.ItemId.ShouldBe(checkInId);
        record.Outcome.ShouldBe("Succeeded");
        record.CorrelationId.ShouldBe("audit-check-in-1");
        record.OccurredAt.ShouldBeInRange(before, DateTimeOffset.UtcNow.AddSeconds(1));
        record.Changes.Select(c => (c.Field, c.OldValue, c.NewValue)).ShouldBe(
            [("ticketId", null, ticket.Id.ToString()), ("eventId", null, eventId.ToString()), ("gate", null, "North door")],
            ignoreOrder: true);
        var text = string.Join(' ', record.Changes.Select(c => c.NewValue));
        text.ShouldNotContain(ticket.Code);
        text.ShouldNotContain("Ada Attendee");
        text.ShouldNotContain("ada@example.com");
        (await CheckInAuditRecordsAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task Without_a_gate_the_record_lists_no_gate_change()
    {
        var (eventId, _, ticket) = await ArrangeTicketAsync();

        var data = await AdmitAsync(DoorStaff(), eventId, ticket.Code);

        var record = (await TestData.ReadAuditRecordsAsync(Factory.ConnectionString, data["id"]!.GetValue<Guid>())).ShouldHaveSingleItem();
        record.Changes.Select(c => c.Field).ShouldBe(["ticketId", "eventId"], ignoreOrder: true);
    }

    [Fact]
    public async Task Every_refusal_writes_no_audit_record_and_no_check_in()
    {
        var eventId = await InsertLiveEventAsync();
        var typeId = await InsertTicketTypeAsync(eventId);
        var voided = await IssueTicketAsync(eventId, typeId, orderStatus: "refunded");
        var used = await IssueTicketAsync(eventId, typeId);
        var otherEvent = await InsertLiveEventAsync(title: "Other");
        var otherType = await InsertTicketTypeAsync(otherEvent);
        var other = await IssueTicketAsync(otherEvent, otherType);
        var closed = await InsertEventAsync(startsAt: DateTimeOffset.UtcNow.AddDays(30), endsAt: DateTimeOffset.UtcNow.AddDays(31));
        var door = DoorStaff();
        await AdmitAsync(door, eventId, used.Code);
        var auditBefore = await CheckInAuditRecordsAsync();
        var rowsBefore = await CheckInRowsAsync();

        var refusals = new[]
        {
            await CheckInAsync(door, eventId, "not-a-code"),
            await CheckInAsync(door, eventId, voided.Code),
            await CheckInAsync(door, eventId, other.Code),
            await CheckInAsync(door, eventId, used.Code),
            await CheckInAsync(door, closed, used.Code),
            await CheckInAsync(door, Guid.NewGuid(), used.Code),
            await CheckInAsync(door, eventId, ""),
        };

        refusals.Select(r => (int)r.StatusCode).ShouldBe([404, 422, 422, 422, 422, 404, 400]);
        (await CheckInAuditRecordsAsync()).ShouldBe(auditBefore);
        (await CheckInRowsAsync()).ShouldBe(rowsBefore);
    }

    [Fact]
    public async Task A_failure_after_the_insert_but_before_the_commit_leaves_neither_the_check_in_nor_its_audit_record()
    {
        var (eventId, _, ticket) = await ArrangeTicketAsync();
        await OrderTestHelpers.ExecuteAsync(
            Factory.ConnectionString,
            """
            CREATE OR REPLACE FUNCTION fail_audit_insert() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF NEW.item_type = 'check-in' THEN
                    RAISE EXCEPTION 'audit insert failed' USING ERRCODE = 'P0001';
                END IF;
                RETURN NEW;
            END;
            $$;
            CREATE TRIGGER fail_audit_insert BEFORE INSERT ON audit_records FOR EACH ROW EXECUTE FUNCTION fail_audit_insert();
            """);
        try
        {
            var response = await CheckInAsync(DoorStaff(), eventId, ticket.Code);

            response.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
            (await CheckInRowsAsync()).ShouldBe(0);
            (await CheckInAuditRecordsAsync()).ShouldBe(0);
        }
        finally
        {
            await OrderTestHelpers.ExecuteAsync(
                Factory.ConnectionString,
                "DROP TRIGGER IF EXISTS fail_audit_insert ON audit_records; DROP FUNCTION IF EXISTS fail_audit_insert();");
        }

        (await CheckInAsync(DoorStaff(), eventId, ticket.Code)).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await CheckInRowsAsync()).ShouldBe(1);
        (await CheckInAuditRecordsAsync()).ShouldBe(1);
    }
}
