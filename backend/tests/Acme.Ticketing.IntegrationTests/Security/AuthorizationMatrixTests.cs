using System.Net;
using System.Net.Http.Json;
using Acme.Ticketing.Application.Identity;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Acme.Ticketing.IntegrationTests.Notifications;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Acme.Ticketing.IntegrationTests.Security;

/// <summary>
/// TST-04, FR-113, SC-102 (research R36): every endpoint is either public on purpose or bound to a permission
/// policy, and every protected operation refuses no credential (401), a credential without the permission (403)
/// and another organizer's item (404). Feature 004 (FR-323, SC-306): the 8 order operations, another attendee's order (404)
/// and the attendee role on every feature 001–003 operation (403). A new endpoint fails <see cref="Every_endpoint_is_public_or_bound_to_a_permission_and_listed_in_the_matrix"/>
/// until it is added to <see cref="Operations"/>, so the three checks cover it too.
/// </summary>
public sealed class AuthorizationMatrixTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    /// <summary>Every protected operation: method, route template (as a test sends it) and permission.</summary>
    private static readonly (string Method, string Path, string Permission)[] Operations =
    [
        ("GET", "/api/v1/events", Permissions.EventsRead),
        ("GET", "/api/v1/events/{id}", Permissions.EventsRead),
        ("POST", "/api/v1/events", Permissions.EventsWrite),
        ("PUT", "/api/v1/events/{id}", Permissions.EventsWrite),
        ("DELETE", "/api/v1/events/{id}", Permissions.EventsWrite),
        ("GET", "/api/v1/audit-records", Permissions.AuditRead),
        ("GET", "/api/v1/venues", Permissions.VenuesRead),
        ("GET", "/api/v1/venues/{id}", Permissions.VenuesRead),
        ("POST", "/api/v1/venues", Permissions.VenuesWrite),
        ("PUT", "/api/v1/venues/{id}", Permissions.VenuesWrite),
        ("DELETE", "/api/v1/venues/{id}", Permissions.VenuesWrite),
        ("GET", "/api/v1/events/{eventId}/ticket-types", Permissions.TicketTypesRead),
        ("GET", "/api/v1/events/{eventId}/ticket-types/{id}", Permissions.TicketTypesRead),
        ("POST", "/api/v1/events/{eventId}/ticket-types", Permissions.TicketTypesWrite),
        ("PUT", "/api/v1/events/{eventId}/ticket-types/{id}", Permissions.TicketTypesWrite),
        ("DELETE", "/api/v1/events/{eventId}/ticket-types/{id}", Permissions.TicketTypesWrite),
        ("POST", "/api/v1/me/orders", Permissions.OrdersBuy),
        ("GET", "/api/v1/me/orders", Permissions.OrdersBuy),
        ("GET", "/api/v1/me/orders/{orderId}", Permissions.OrdersBuy),
        ("POST", "/api/v1/me/orders/{orderId}/pay", Permissions.OrdersBuy),
        ("POST", "/api/v1/me/orders/{orderId}/cancel", Permissions.OrdersBuy),
        ("GET", "/api/v1/orders", Permissions.OrdersRead),
        ("GET", "/api/v1/orders/{orderId}", Permissions.OrdersRead),
        ("POST", "/api/v1/orders/{orderId}/refund", Permissions.OrdersRefund),
        ("POST", "/api/v1/events/{eventId}/check-ins", Permissions.CheckInsWrite),
        ("GET", "/api/v1/events/{eventId}/check-ins", Permissions.CheckInsRead),
        ("GET", "/api/v1/events/{eventId}/attendance", Permissions.CheckInsRead),
        ("POST", "/api/v1/events/{eventId}/ticket-lookups", Permissions.CheckInsLookup),
        ("GET", "/api/v1/notification-settings", Permissions.NotificationsRead),
        ("PUT", "/api/v1/notification-settings", Permissions.NotificationsManage),
        ("GET", "/api/v1/alert-preferences", Permissions.NotificationsRead),
        ("GET", "/api/v1/alert-preferences/{userId}", Permissions.NotificationsRead),
        ("PUT", "/api/v1/alert-preferences/{userId}", Permissions.NotificationsManage),
        ("DELETE", "/api/v1/alert-preferences/{userId}", Permissions.NotificationsManage),
        ("GET", "/api/v1/notification-messages", Permissions.NotificationsRead),
        ("GET", "/api/v1/notification-messages/{id}", Permissions.NotificationsRead),
        ("POST", "/api/v1/notification-messages", Permissions.NotificationsManage),
        ("POST", "/api/v1/notification-messages/{id}/retries", Permissions.NotificationsManage),
    ];

    /// <summary>The attendee of organizer A who owns the orders <see cref="ExistingItemsAsync"/> inserts.</summary>
    private const string OwnerAttendee = "attendee-1";

    public static TheoryData<string, string, string> ProtectedOperations
    {
        get
        {
            var data = new TheoryData<string, string, string>();
            foreach (var (method, path, permission) in Operations)
            {
                data.Add(method, path, permission);
            }

            return data;
        }
    }

    /// <summary>The live-update hub exists only while live updates are on; its own policy and tests are in the Live folder.</summary>
    private static bool IsLiveHub(RouteEndpoint endpoint) =>
        endpoint.RoutePattern.RawText?.StartsWith("api/v1/live", StringComparison.OrdinalIgnoreCase) == true
        || endpoint.RoutePattern.RawText?.StartsWith("/api/v1/live", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Public on purpose (contracts/security-http.md "Credential").</summary>
    private static readonly string[] PublicRoutes = ["health/live", "health/ready"];

    [Fact]
    public void Every_endpoint_is_public_or_bound_to_a_permission_and_listed_in_the_matrix()
    {
        var endpoints = Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => !IsTestOnly(e) && !IsLiveHub(e))
            .ToList();
        endpoints.ShouldNotBeEmpty();

        var found = new HashSet<(string, string, string)>();
        foreach (var endpoint in endpoints)
        {
            var route = Normalize(endpoint.RoutePattern.RawText);
            if (endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            {
                PublicRoutes.ShouldContain(route, $"{endpoint.DisplayName} is public but not on the public list");
                continue;
            }

            var policies = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(a => a.Policy).Where(p => p is not null).ToList();
            var permission = policies.ShouldHaveSingleItem($"{endpoint.DisplayName} has no permission policy");
            Permissions.All.Append(Permissions.CheckInsLookup).ShouldContain(permission!, $"{endpoint.DisplayName} uses an unknown policy");

            var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [];
            foreach (var method in methods)
            {
                found.Add((method, $"/{route}", permission!));
            }
        }

        found.ShouldBe(Operations, ignoreOrder: true);
    }

    [Theory]
    [MemberData(nameof(ProtectedOperations))]
    public async Task No_credential_gets_401(string method, string path, string permission)
    {
        _ = permission;
        var item = await ExistingItemsAsync(path, TestData.OrganizerA);

        using var request = Request(method, path, item);
        var response = await AnonymousClient.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [MemberData(nameof(ProtectedOperations))]
    public async Task A_credential_without_the_permission_gets_403(string method, string path, string permission)
    {
        var item = await ExistingItemsAsync(path, TestData.OrganizerA);

        // No role at all, and the strongest role that still lacks this permission.
        var lacking = Roles.All.Where(role => !Grants(role, permission))
            .OrderByDescending(role => RolePermissions.For([role]).Count)
            .Take(1)
            .Select(role => new[] { role })
            .Prepend([]);
        foreach (var roles in lacking)
        {
            var client = ClientFor("lacking", TestData.OrganizerA, roles);
            using var request = Request(method, path, item);

            (await client.SendAsync(request)).StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"roles: [{string.Join(", ", roles)}]");
        }
    }

    [Theory]
    [MemberData(nameof(ProtectedOperations))]
    public async Task Another_organizers_item_gets_404(string method, string path, string permission)
    {
        _ = permission;
        if (!path.Contains('{', StringComparison.Ordinal))
        {
            // A top-level collection route has no item to protect; isolation of lists is in TenantIsolationTests.
            return;
        }

        if (method == "PUT" && path.StartsWith("/api/v1/alert-preferences/", StringComparison.Ordinal))
        {
            // Creates or replaces: organizer B's call makes B's own preference (201), it never reaches A's (NotificationsAuthorizationMatrixTests).
            return;
        }

        // Organizer A's item, addressed by organizer B's user who holds the permission: an administrator, or for the
        // attendee's own orders an attendee of organizer B.
        var item = await ExistingItemsAsync(path, TestData.OrganizerA);
        var callerB = IsAttendeeRoute(path)
            ? ClientWithToken(TestTokens.Attendee(1, TestData.OrganizerB))
            : ClientFor("bob", TestData.OrganizerB, [TestTokens.OrganizerAdmin]);
        using var request = Request(method, path, item);
        (await callerB.SendAsync(request)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    /// <summary>FR-323: another attendee of the same organizer can't reach an attendee's order either.</summary>
    [Theory]
    [MemberData(nameof(ProtectedOperations))]
    public async Task Another_attendees_order_gets_404(string method, string path, string permission)
    {
        _ = permission;
        if (!IsAttendeeRoute(path) || !path.Contains("{orderId}", StringComparison.Ordinal))
        {
            return;
        }

        var item = await ExistingItemsAsync(path, TestData.OrganizerA);
        var otherAttendee = ClientWithToken(TestTokens.Attendee(2, TestData.OrganizerA));
        using var request = Request(method, path, item);

        (await otherAttendee.SendAsync(request)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    /// <summary>FR-322, SC-306: the attendee role has no feature 001–003 permission and no organizer order permission.</summary>
    [Theory]
    [MemberData(nameof(ProtectedOperations))]
    public async Task The_attendee_role_gets_403_on_every_operation_but_its_own_orders(string method, string path, string permission)
    {
        if (permission == Permissions.OrdersBuy)
        {
            return;
        }

        var item = await ExistingItemsAsync(path, TestData.OrganizerA);
        var attendee = ClientWithToken(TestTokens.Attendee(1, TestData.OrganizerA));
        using var request = Request(method, path, item);

        (await attendee.SendAsync(request)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    /// <summary>Whether <paramref name="role"/> passes the policy: the lookup policy accepts either check-in permission (feature 006 research R87).</summary>
    private static bool Grants(string role, string permission)
    {
        var granted = RolePermissions.For([role]);
        return permission == Permissions.CheckInsLookup
            ? granted.Contains(Permissions.CheckInsWrite) || granted.Contains(Permissions.CheckInsRead)
            : granted.Contains(permission);
    }

    private static bool IsAttendeeRoute(string path) => path.StartsWith("/api/v1/me/", StringComparison.Ordinal);

    /// <summary>The route parameters of an existing item of <paramref name="organizer"/> for <paramref name="path"/>.</summary>
    private async Task<IReadOnlyDictionary<string, Guid>> ExistingItemsAsync(string path, Guid organizer)
    {
        if (path.StartsWith("/api/v1/alert-preferences/", StringComparison.Ordinal))
        {
            var userId = Guid.CreateVersion7();
            await NotificationTestSupport.SaveAlertAsync(Factory, organizer, userId.ToString("D"), "matrix@organizer.example", "order-paid");
            return new Dictionary<string, Guid> { ["{userId}"] = userId };
        }

        if (path.StartsWith("/api/v1/notification-messages/", StringComparison.Ordinal))
        {
            return new Dictionary<string, Guid> { ["{id}"] = await NotificationTestSupport.InsertMessageAsync(Factory, organizer, "failed") };
        }

        if (path.StartsWith("/api/v1/venues", StringComparison.Ordinal))
        {
            return new Dictionary<string, Guid> { ["{id}"] = await TestData.InsertVenueAsync(Factory.ConnectionString, tenantId: organizer) };
        }

        if (path.Contains("/ticket-types", StringComparison.Ordinal))
        {
            var eventId = await TestData.InsertEventAsync(Factory.ConnectionString, tenantId: organizer);
            var ticketTypeId = await TestData.InsertTicketTypeAsync(Factory.ConnectionString, eventId, tenantId: organizer);
            return new Dictionary<string, Guid> { ["{eventId}"] = eventId, ["{id}"] = ticketTypeId };
        }

        if (path.Contains("/check-ins", StringComparison.Ordinal)
            || path.Contains("/attendance", StringComparison.Ordinal)
            || path.Contains("/ticket-lookups", StringComparison.Ordinal))
        {
            return new Dictionary<string, Guid> { ["{eventId}"] = await TestData.InsertEventAsync(Factory.ConnectionString, tenantId: organizer) };
        }

        if (path.Contains("orders", StringComparison.Ordinal))
        {
            var eventId = await TestData.InsertEventAsync(Factory.ConnectionString, tenantId: organizer);
            var ticketTypeId = await TestData.InsertTicketTypeAsync(Factory.ConnectionString, eventId, tenantId: organizer);
            var orderId = await OrderTestHelpers.InsertOrderAsync(
                Factory.ConnectionString,
                organizer,
                eventId,
                OwnerAttendee,
                "awaiting_payment",
                [new OrderTestHelpers.LineSpec(ticketTypeId, 1)]);
            return new Dictionary<string, Guid> { ["{orderId}"] = orderId, ["{eventId}"] = eventId, ["{ticketTypeId}"] = ticketTypeId };
        }

        return new Dictionary<string, Guid>
        {
            ["{id}"] = path.StartsWith("/api/v1/events", StringComparison.Ordinal)
                ? await TestData.InsertEventAsync(Factory.ConnectionString, tenantId: organizer)
                : Guid.CreateVersion7(),
        };
    }

    private static HttpRequestMessage Request(string method, string path, IReadOnlyDictionary<string, Guid> items)
    {
        var url = items.Aggregate(path, (current, item) => current.Replace(item.Key, item.Value.ToString(), StringComparison.Ordinal));
        var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (method is "POST" or "PUT")
        {
            request.Content = JsonContent.Create(Body(path, items));
        }

        // Idempotent operations need a key to get past the key check to the 404.
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return request;
    }

    /// <summary>A valid body for the resource, so only the credential decides the outcome.</summary>
    private static object Body(string path, IReadOnlyDictionary<string, Guid> items)
    {
        if (path == "/api/v1/me/orders")
        {
            return new
            {
                eventId = items.GetValueOrDefault("{eventId}"),
                buyerName = "Matrix Buyer",
                buyerEmail = "matrix@example.com",
                lines = new[] { new { ticketTypeId = items.GetValueOrDefault("{ticketTypeId}"), quantity = 1 } },
            };
        }

        if (path == "/api/v1/notification-settings")
        {
            return new { enabled = true, language = "en", attendeeConfirmations = new { email = true, sms = false }, version = 0 };
        }

        if (path.StartsWith("/api/v1/alert-preferences/", StringComparison.Ordinal))
        {
            return new { email = "matrix@organizer.example", version = 1, subscriptions = new[] { new { kind = "order-paid", channel = "email" } } };
        }

        if (path == "/api/v1/notification-messages")
        {
            return new { channel = "email", to = "matrix@organizer.example" };
        }

        if (path.EndsWith("/retries", StringComparison.Ordinal))
        {
            return new { };
        }

        if (path.EndsWith("/pay", StringComparison.Ordinal))
        {
            return new { paymentToken = "tok_sandbox_success" };
        }

        if (path.EndsWith("/check-ins", StringComparison.Ordinal) || path.EndsWith("/ticket-lookups", StringComparison.Ordinal))
        {
            return new { ticketCode = "01HZX3K9M2Q7V8W4R6T5Y0B1CD" };
        }

        if (path.Contains("orders", StringComparison.Ordinal))
        {
            return new { };
        }

        if (path.StartsWith("/api/v1/venues", StringComparison.Ordinal))
        {
            return new { name = "Matrix hall", addressLine1 = "Main St 1", city = "Berlin", country = "DE", timeZone = "Europe/Berlin", capacity = 100, version = 1 };
        }

        if (path.Contains("/ticket-types", StringComparison.Ordinal))
        {
            return new { name = "Matrix ticket", price = 10, currency = "EUR", quantity = 10, version = 1 };
        }

        var start = DateTimeOffset.UtcNow.AddDays(10);
        return new { title = "Matrix", startsAt = start, endsAt = start.AddHours(1), version = 1 };
    }

    /// <summary>Endpoints that exist only in the test host (research R36).</summary>
    private static bool IsTestOnly(RouteEndpoint endpoint) =>
        endpoint.Metadata.GetMetadata<ControllerActionDescriptor>()?.ControllerTypeInfo.Assembly == typeof(AuthorizationMatrixTests).Assembly;

    /// <summary><c>api/v{version:apiVersion}/events/{id:guid}</c> → <c>api/v1/events/{id}</c>.</summary>
    private static string Normalize(string? template) =>
        System.Text.RegularExpressions.Regex.Replace(
            (template ?? string.Empty).Trim('/').Replace("v{version:apiVersion}", "v1", StringComparison.Ordinal),
            @"\{(\w+):[^}]+\}",
            "{$1}");
}
