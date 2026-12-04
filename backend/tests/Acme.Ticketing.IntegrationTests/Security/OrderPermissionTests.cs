using System.Net;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Security;

/// <summary>
/// FR-322, FR-323 (T099): each role gets exactly what contracts/permissions-and-audit.md "Permissions per new operation"
/// allows on the order operations, and an attendee of a deactivated organizer gets 403.
/// </summary>
public sealed class OrderPermissionTests(ApiFactory factory) : OrderTestBase(factory)
{
    private const string Admin = TestTokens.OrganizerAdmin;
    private const string Manager = TestTokens.EventManager;
    private const string Door = TestTokens.DoorStaff;
    private const string Buyer = TestTokens.AttendeeRole;

    public static TheoryData<string, string, string, HttpStatusCode> Table { get; } = new()
    {
        { Admin, "GET", "orders", HttpStatusCode.OK },
        { Manager, "GET", "orders", HttpStatusCode.OK },
        { Door, "GET", "orders", HttpStatusCode.Forbidden },
        { Buyer, "GET", "orders", HttpStatusCode.Forbidden },
        { Admin, "GET", "orders/{id}", HttpStatusCode.OK },
        { Manager, "GET", "orders/{id}", HttpStatusCode.OK },
        { Door, "GET", "orders/{id}", HttpStatusCode.Forbidden },
        { Buyer, "GET", "orders/{id}", HttpStatusCode.Forbidden },
        { Admin, "POST", "orders/{id}/refund", HttpStatusCode.OK },
        { Manager, "POST", "orders/{id}/refund", HttpStatusCode.Forbidden },
        { Door, "POST", "orders/{id}/refund", HttpStatusCode.Forbidden },
        { Buyer, "POST", "orders/{id}/refund", HttpStatusCode.Forbidden },
        { Buyer, "GET", "me/orders", HttpStatusCode.OK },
        { Buyer, "GET", "me/orders/{id}", HttpStatusCode.OK },
        { Buyer, "POST", "me/orders/{id}/cancel", HttpStatusCode.OK },
        { Admin, "GET", "me/orders", HttpStatusCode.Forbidden },
        { Manager, "GET", "me/orders", HttpStatusCode.Forbidden },
        { Door, "GET", "me/orders", HttpStatusCode.Forbidden },
        { Admin, "POST", "me/orders/{id}/pay", HttpStatusCode.Forbidden },
        { Manager, "POST", "me/orders/{id}/cancel", HttpStatusCode.Forbidden },
        { Door, "GET", "me/orders/{id}", HttpStatusCode.Forbidden },
    };

    [Theory]
    [MemberData(nameof(Table))]
    public async Task Each_role_gets_exactly_its_order_permissions(string role, string method, string path, HttpStatusCode expected)
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var spec = new[] { new OrderTestHelpers.LineSpec(typeId, 1) };
        var orderId = await OrderTestHelpers.InsertOrderAsync(
            Factory.ConnectionString,
            TestData.OrganizerA,
            eventId,
            "attendee-1",
            path.EndsWith("refund", StringComparison.Ordinal) ? "paid" : "awaiting_payment",
            spec,
            tickets: path.EndsWith("refund", StringComparison.Ordinal));
        var client = role == Buyer ? Attendee(1) : ClientFor($"user-{role}", TestData.OrganizerA, [role]);
        var request = new HttpRequestMessage(new HttpMethod(method), $"/api/v1/{path.Replace("{id}", orderId.ToString(), StringComparison.Ordinal)}");
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        if (path.EndsWith("pay", StringComparison.Ordinal))
        {
            request.Content = System.Net.Http.Json.JsonContent.Create(new { paymentToken = SuccessToken });
        }

        var response = await client.SendAsync(request);

        response.StatusCode.ShouldBe(expected, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task An_attendee_of_a_deactivated_organizer_is_403()
    {
        await TestData.SetOrganizerStatusAsync(Factory.ConnectionString, TestData.OrganizerA, "Suspended");

        (await Attendee(1).GetAsync(MyOrders)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }
}
