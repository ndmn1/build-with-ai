using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Npgsql;

namespace Acme.Ticketing.IntegrationTests.Infrastructure;

/// <summary>One issued ticket with its code, as the attendee would show it at the door.</summary>
public sealed record IssuedTicket(Guid Id, string Code, Guid OrderId);

/// <summary>
/// Shared arrangement for the feature 006 check-in tests (research R95): routes, door staff, event manager and foreign
/// organizer clients, an event that is open for check-in now, paid (or refunded) orders with their ticket codes, and requests
/// with an <c>Idempotency-Key</c>. Orders are built straight in the database where only their tickets matter, and through the
/// API where the purchase and the refund themselves are part of the test.
/// </summary>
public abstract class CheckInTestBase(ApiFactory factory) : OrderTestBase(factory)
{
    protected static string CheckInsRoute(Guid eventId) => $"/api/v1/events/{eventId}/check-ins";

    protected static string AttendanceRoute(Guid eventId) => $"/api/v1/events/{eventId}/attendance";

    protected static string LookupRoute(Guid eventId) => $"/api/v1/events/{eventId}/ticket-lookups";

    /// <summary>Door staff member <paramref name="userId"/> of organizer A (or <paramref name="tenantId"/>).</summary>
    protected HttpClient DoorStaff(string userId = "door-1", string displayName = "Dana Door", Guid? tenantId = null) =>
        ClientWithToken(TestTokens.DoorStaffUser(userId, tenantId, displayName));

    protected HttpClient EventManager(string userId = "manager-1") => ClientWithToken(TestTokens.EventManagerUser(userId));

    /// <summary>The administrator of organizer B, the other organizer every isolation test uses.</summary>
    protected HttpClient OtherOrganizerAdmin() => ClientWithToken(TestTokens.AdminOf(TestData.OrganizerB));

    /// <summary>An event that started an hour ago and ends in two hours: open for check-in under the default settings.</summary>
    protected Task<Guid> InsertLiveEventAsync(Guid? tenantId = null, string title = "Spring Festival") =>
        InsertEventAsync(tenantId, startsAt: DateTimeOffset.UtcNow.AddHours(-1), endsAt: DateTimeOffset.UtcNow.AddHours(2), title: title);

    /// <summary>
    /// Inserts one paid order of <paramref name="count"/> tickets of <paramref name="ticketTypeId"/> (status <c>paid</c>, or
    /// <c>refunded</c> for void tickets) and returns the tickets with their codes.
    /// </summary>
    protected async Task<IReadOnlyList<IssuedTicket>> IssueTicketsAsync(
        Guid eventId,
        Guid ticketTypeId,
        int count,
        Guid? tenantId = null,
        string typeName = "General admission",
        string orderStatus = "paid")
    {
        var tenant = tenantId ?? TestData.OrganizerA;
        var orderId = await OrderTestHelpers.InsertOrderAsync(
            Factory.ConnectionString, tenant, eventId, "buyer-1", orderStatus, [new(ticketTypeId, count, 25.00m, typeName)], tickets: true);
        return await TicketsOfOrderAsync(orderId);
    }

    protected async Task<IssuedTicket> IssueTicketAsync(Guid eventId, Guid ticketTypeId, Guid? tenantId = null, string typeName = "General admission", string orderStatus = "paid") =>
        (await IssueTicketsAsync(eventId, ticketTypeId, 1, tenantId, typeName, orderStatus)).Single();

    /// <summary>An event that is open now, one ticket type and one valid ticket of it, all of organizer A.</summary>
    protected async Task<(Guid EventId, Guid TicketTypeId, IssuedTicket Ticket)> ArrangeTicketAsync()
    {
        var eventId = await InsertLiveEventAsync();
        var typeId = await InsertTicketTypeAsync(eventId);
        return (eventId, typeId, await IssueTicketAsync(eventId, typeId));
    }

    /// <summary>Buys and pays an order through the API (attendee 1 of organizer A) and returns its tickets.</summary>
    protected async Task<(Guid OrderId, IReadOnlyList<IssuedTicket> Tickets)> BuyAsync(Guid eventId, Guid ticketTypeId, int quantity)
    {
        var attendee = Attendee();
        var orderId = (await PlaceAsync(attendee, eventId, (ticketTypeId, quantity)))["id"]!.GetValue<Guid>();
        await PayAsync(attendee, orderId);
        return (orderId, await TicketsOfOrderAsync(orderId));
    }

    /// <summary>Refunds an order through the API as the organizer's administrator, and asserts 200.</summary>
    protected async Task RefundAsync(Guid orderId)
    {
        var response = await PostAsync(Client, RefundRoute(orderId), null);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    protected async Task<IReadOnlyList<IssuedTicket>> TicketsOfOrderAsync(Guid orderId)
    {
        await using var connection = new NpgsqlConnection(Factory.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT id, code FROM tickets WHERE order_id = @order ORDER BY id", connection);
        command.Parameters.AddWithValue("order", orderId);
        var tickets = new List<IssuedTicket>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            tickets.Add(new IssuedTicket(reader.GetGuid(0), reader.GetString(1), orderId));
        }

        return tickets;
    }

    /// <summary>POSTs a check-in with <paramref name="key"/> (a new key when null).</summary>
    protected static Task<HttpResponseMessage> CheckInAsync(HttpClient client, Guid eventId, string? code, string? gate = null, string? key = null) =>
        PostAsync(client, CheckInsRoute(eventId), new { ticketCode = code, gate }, key);

    /// <summary>Checks in and asserts 201; returns the response <c>data</c>.</summary>
    protected static async Task<JsonNode> AdmitAsync(HttpClient client, Guid eventId, string code, string? gate = null, string? key = null)
    {
        var response = await CheckInAsync(client, eventId, code, gate, key);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await ReadJsonAsync(response))["data"]!;
    }

    protected static Task<HttpResponseMessage> LookupAsync(HttpClient client, Guid eventId, string? code) =>
        client.PostAsJsonAsync(LookupRoute(eventId), new { ticketCode = code });

    /// <summary>Inserts a check-in row straight into the database, to arrange history at known times, gates and ids.</summary>
    protected async Task<Guid> InsertCheckInAsync(
        Guid eventId,
        IssuedTicket ticket,
        DateTimeOffset at,
        string? gate = null,
        string staffId = "door-1",
        string? staffName = "Dana Door",
        Guid? id = null,
        Guid? tenantId = null,
        Guid? ticketTypeId = null,
        string ticketTypeName = "General admission")
    {
        var checkInId = id ?? Guid.CreateVersion7();
        await using var connection = new NpgsqlConnection(Factory.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO check_ins (id, tenant_id, event_id, ticket_id, ticket_type_id, ticket_type_name, checked_in_at, gate, staff_id, staff_name,
                                   version, created_at, created_by, updated_at, updated_by)
            VALUES (@id, @tenant, @event, @ticket, @type, @typeName, @at, @gate, @staffId, @staffName, 1, @at, @staffId, @at, @staffId)
            """,
            connection);
        command.Parameters.AddWithValue("id", checkInId);
        command.Parameters.AddWithValue("tenant", tenantId ?? TestData.OrganizerA);
        command.Parameters.AddWithValue("event", eventId);
        command.Parameters.AddWithValue("ticket", ticket.Id);
        command.Parameters.AddWithValue("type", (object?)ticketTypeId ?? DBNull.Value);
        command.Parameters.AddWithValue("typeName", ticketTypeName);
        command.Parameters.AddWithValue("at", at);
        command.Parameters.AddWithValue("gate", (object?)gate ?? DBNull.Value);
        command.Parameters.AddWithValue("staffId", staffId);
        command.Parameters.AddWithValue("staffName", (object?)staffName ?? DBNull.Value);
        await command.ExecuteNonQueryAsync();
        return checkInId;
    }

    protected Task<long> CheckInRowsAsync() => CountAsync("check_ins");

    protected Task<long> CheckInAuditRecordsAsync() =>
        OrderTestHelpers.ScalarAsync<long>(Factory.ConnectionString, "SELECT count(*) FROM audit_records WHERE item_type = 'check-in'");

    /// <summary>A problem body without the members that differ per request, for "byte-identical" comparisons.</summary>
    protected static string StableProblemText(JsonNode problem)
    {
        var copy = JsonNode.Parse(problem.ToJsonString())!.AsObject();
        copy.Remove("traceId");
        copy.Remove("correlationId");
        copy.Remove("instance");
        return copy.ToJsonString();
    }
}
