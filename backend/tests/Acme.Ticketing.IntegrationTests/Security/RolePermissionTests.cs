using System.Net;
using System.Net.Http.Json;
using Acme.Ticketing.Application.Identity;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;

namespace Acme.Ticketing.IntegrationTests.Security;

/// <summary>
/// US3 (FR-110–FR-112): each role can do exactly what contracts/security-http.md "Permissions per operation"
/// allows; a refusal comes before validation and before the item is looked up, and changes nothing.
/// </summary>
public sealed class RolePermissionTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    /// <summary>contracts/security-http.md "Permissions per operation", one row per role and operation.</summary>
    public static TheoryData<string, string, string, HttpStatusCode> PermissionTable { get; } = new()
    {
        { TestTokens.OrganizerAdmin, "GET", "/api/v1/events", HttpStatusCode.OK },
        { TestTokens.OrganizerAdmin, "GET", "/api/v1/events/{id}", HttpStatusCode.OK },
        { TestTokens.OrganizerAdmin, "POST", "/api/v1/events", HttpStatusCode.Created },
        { TestTokens.OrganizerAdmin, "PUT", "/api/v1/events/{id}", HttpStatusCode.OK },
        { TestTokens.OrganizerAdmin, "DELETE", "/api/v1/events/{id}", HttpStatusCode.NoContent },
        { TestTokens.OrganizerAdmin, "GET", "/api/v1/audit-records", HttpStatusCode.OK },
        { TestTokens.EventManager, "GET", "/api/v1/events", HttpStatusCode.OK },
        { TestTokens.EventManager, "GET", "/api/v1/events/{id}", HttpStatusCode.OK },
        { TestTokens.EventManager, "POST", "/api/v1/events", HttpStatusCode.Created },
        { TestTokens.EventManager, "PUT", "/api/v1/events/{id}", HttpStatusCode.OK },
        { TestTokens.EventManager, "DELETE", "/api/v1/events/{id}", HttpStatusCode.NoContent },
        { TestTokens.EventManager, "GET", "/api/v1/audit-records", HttpStatusCode.Forbidden },
        { TestTokens.DoorStaff, "GET", "/api/v1/events", HttpStatusCode.OK },
        { TestTokens.DoorStaff, "GET", "/api/v1/events/{id}", HttpStatusCode.OK },
        { TestTokens.DoorStaff, "POST", "/api/v1/events", HttpStatusCode.Forbidden },
        { TestTokens.DoorStaff, "PUT", "/api/v1/events/{id}", HttpStatusCode.Forbidden },
        { TestTokens.DoorStaff, "DELETE", "/api/v1/events/{id}", HttpStatusCode.Forbidden },
        { TestTokens.DoorStaff, "GET", "/api/v1/audit-records", HttpStatusCode.Forbidden },
        { "guest", "GET", "/api/v1/events", HttpStatusCode.Forbidden },
        { "guest", "GET", "/api/v1/events/{id}", HttpStatusCode.Forbidden },
        { "guest", "POST", "/api/v1/events", HttpStatusCode.Forbidden },
        { "guest", "PUT", "/api/v1/events/{id}", HttpStatusCode.Forbidden },
        { "guest", "DELETE", "/api/v1/events/{id}", HttpStatusCode.Forbidden },
        { "guest", "GET", "/api/v1/audit-records", HttpStatusCode.Forbidden },
    };

    [Theory]
    [MemberData(nameof(PermissionTable))]
    public async Task Each_role_gets_exactly_its_permissions(string role, string method, string path, HttpStatusCode expected)
    {
        var existing = await TestData.InsertEventAsync(Factory.ConnectionString, title: "Existing");
        var client = ClientFor($"user-{role}", TestData.OrganizerA, [role]);

        using var request = Request(method, path.Replace("{id}", existing.ToString(), StringComparison.Ordinal));
        var response = await client.SendAsync(request);

        response.StatusCode.ShouldBe(expected);
        if (expected == HttpStatusCode.Forbidden)
        {
            await ShouldBeForbiddenAsync(response);
            await ShouldBeUnchangedAsync(existing);
        }
    }

    /// <summary>
    /// Feature 003, contracts/permissions-and-audit.md "Permissions per new operation" (FR-220, US4-1). Placeholders:
    /// <c>{venueId}</c> a venue no event uses, <c>{eventId}</c> an event without a venue, <c>{ticketTypeId}</c> its ticket type.
    /// </summary>
    public static TheoryData<string, string, string, HttpStatusCode> VenueAndTicketTypePermissionTable { get; } = Table(
        (TestTokens.OrganizerAdmin, new[] { HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.Created, HttpStatusCode.OK, HttpStatusCode.NoContent }),
        (TestTokens.EventManager, new[] { HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.Created, HttpStatusCode.OK, HttpStatusCode.NoContent }),
        (TestTokens.DoorStaff, new[] { HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden }),
        ("guest", new[] { HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden }));

    [Theory]
    [MemberData(nameof(VenueAndTicketTypePermissionTable))]
    public async Task Each_role_gets_exactly_its_venue_and_ticket_type_permissions(string role, string method, string path, HttpStatusCode expected)
    {
        var venue = await TestData.InsertVenueAsync(Factory.ConnectionString, name: "Existing venue");
        var eventId = await TestData.InsertEventAsync(Factory.ConnectionString, title: "Existing");
        var ticketType = await TestData.InsertTicketTypeAsync(Factory.ConnectionString, eventId, name: "Existing type");
        var client = ClientFor($"user-{role}", TestData.OrganizerA, [role]);
        var url = path
            .Replace("{venueId}", venue.ToString(), StringComparison.Ordinal)
            .Replace("{eventId}", eventId.ToString(), StringComparison.Ordinal)
            .Replace("{ticketTypeId}", ticketType.ToString(), StringComparison.Ordinal);

        using var request = NewResourceRequest(method, url);
        var response = await client.SendAsync(request);

        response.StatusCode.ShouldBe(expected, await response.Content.ReadAsStringAsync());
        if (expected == HttpStatusCode.Forbidden)
        {
            await ShouldBeForbiddenAsync(response);
            (await TestData.ReadVenueAsync(Factory.ConnectionString, venue))!.Value.ShouldBe((500, 1L, "Existing venue"));
            (await TestData.ReadTicketTypeAsync(Factory.ConnectionString, ticketType))!.Value.Version.ShouldBe(1);
            (await TestData.CountRowsAsync(Factory.ConnectionString, "venues")).ShouldBe(1);
            (await TestData.CountRowsAsync(Factory.ConnectionString, "ticket_types")).ShouldBe(1);
        }
    }

    [Theory]
    [InlineData("POST", "/api/v1/venues")]
    [InlineData("PUT", "/api/v1/venues/{id}")]
    [InlineData("DELETE", "/api/v1/venues/{id}")]
    [InlineData("POST", "/api/v1/events/{id}/ticket-types")]
    [InlineData("PUT", "/api/v1/events/{id}/ticket-types/{id}")]
    [InlineData("DELETE", "/api/v1/events/{id}/ticket-types/{id}")]
    public async Task Door_staff_get_403_on_venue_and_ticket_type_writes_even_for_unknown_ids(string method, string path)
    {
        var door = ClientFor("dora", TestData.OrganizerA, [TestTokens.DoorStaff]);

        using var request = NewResourceRequest(method, path.Replace("{id}", Guid.CreateVersion7().ToString(), StringComparison.Ordinal));
        await ShouldBeForbiddenAsync(await door.SendAsync(request));
    }

    [Fact]
    public async Task Door_staff_cannot_set_an_events_venue()
    {
        var venue = await TestData.InsertVenueAsync(Factory.ConnectionString);
        var eventId = await TestData.InsertEventAsync(Factory.ConnectionString, title: "Existing");
        var door = ClientFor("dora", TestData.OrganizerA, [TestTokens.DoorStaff]);
        var start = DateTimeOffset.UtcNow.AddDays(10);

        var response = await door.PutAsJsonAsync($"/api/v1/events/{eventId}", new
        {
            title = "Existing",
            startsAt = start,
            endsAt = start.AddHours(1),
            venueId = venue,
            version = 1,
        });

        await ShouldBeForbiddenAsync(response);
        (await TestData.ReadEventVenueIdAsync(Factory.ConnectionString, eventId)).ShouldBeNull();
    }

    [Fact]
    public async Task Several_roles_give_the_union_of_their_permissions()
    {
        var client = ClientFor("both", TestData.OrganizerA, [TestTokens.DoorStaff, TestTokens.EventManager]);

        using var request = Request("POST", "/api/v1/events");
        (await client.SendAsync(request)).StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Theory]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    public async Task Without_the_permission_another_organizers_event_and_a_missing_one_both_get_403(string method)
    {
        var foreign = await TestData.InsertEventAsync(Factory.ConnectionString, tenantId: TestData.OrganizerB, title: "Existing");
        var door = ClientFor("dora", TestData.OrganizerA, [TestTokens.DoorStaff]);

        using var onForeign = Request(method, $"/api/v1/events/{foreign}");
        using var onMissing = Request(method, $"/api/v1/events/{Guid.CreateVersion7()}");

        await ShouldBeForbiddenAsync(await door.SendAsync(onForeign));
        await ShouldBeForbiddenAsync(await door.SendAsync(onMissing));
        await ShouldBeUnchangedAsync(foreign);
    }

    [Fact]
    public async Task Without_the_permission_an_invalid_body_gets_403_not_400()
    {
        var door = ClientFor("dora", TestData.OrganizerA, [TestTokens.DoorStaff]);

        var response = await door.PostAsJsonAsync("/api/v1/events", new { title = "  ", startsAt = "not-a-date" });

        await ShouldBeForbiddenAsync(response);
        var body = await response.Content.ReadAsStringAsync();
        body.ShouldNotContain("errors");
        (await TestData.CountEventsAsync(Factory.ConnectionString)).ShouldBe(0);
    }

    private static HttpRequestMessage Request(string method, string path)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method is "POST" or "PUT")
        {
            var start = DateTimeOffset.UtcNow.AddDays(10);
            request.Content = JsonContent.Create(new { title = "Changed", startsAt = start, endsAt = start.AddHours(1), version = 1 });
        }

        return request;
    }

    /// <summary>The ten feature 003 operations, each with the status <paramref name="rows"/> gives a role, in this order:
    /// read, read one, create, update, delete.</summary>
    private static TheoryData<string, string, string, HttpStatusCode> Table(params (string Role, HttpStatusCode[] Statuses)[] rows)
    {
        (string Method, string Path)[][] resources =
        [
            [("GET", "/api/v1/venues"), ("GET", "/api/v1/venues/{venueId}"), ("POST", "/api/v1/venues"), ("PUT", "/api/v1/venues/{venueId}"), ("DELETE", "/api/v1/venues/{venueId}")],
            [
                ("GET", "/api/v1/events/{eventId}/ticket-types"),
                ("GET", "/api/v1/events/{eventId}/ticket-types/{ticketTypeId}"),
                ("POST", "/api/v1/events/{eventId}/ticket-types"),
                ("PUT", "/api/v1/events/{eventId}/ticket-types/{ticketTypeId}"),
                ("DELETE", "/api/v1/events/{eventId}/ticket-types/{ticketTypeId}"),
            ],
        ];

        var data = new TheoryData<string, string, string, HttpStatusCode>();
        foreach (var (role, statuses) in rows)
        {
            foreach (var operations in resources)
            {
                for (var i = 0; i < operations.Length; i++)
                {
                    data.Add(role, operations[i].Method, operations[i].Path, statuses[i]);
                }
            }
        }

        return data;
    }

    /// <summary>A request with a valid venue or ticket type body for writes.</summary>
    /// <summary>Feature 006 (T022): door staff gain only the two check-in permissions; the manager reads but cannot check in.</summary>
    [Theory]
    [InlineData(TestTokens.DoorStaff, "POST", HttpStatusCode.Created)]
    [InlineData(TestTokens.OrganizerAdmin, "POST", HttpStatusCode.Created)]
    [InlineData(TestTokens.EventManager, "POST", HttpStatusCode.Forbidden)]
    [InlineData("attendee", "POST", HttpStatusCode.Forbidden)]
    [InlineData("guest", "POST", HttpStatusCode.Forbidden)]
    public async Task Only_door_staff_and_admins_can_check_a_ticket_in(string role, string method, HttpStatusCode expected)
    {
        var eventId = await TestData.InsertEventAsync(Factory.ConnectionString, title: "Live", startsAt: DateTimeOffset.UtcNow.AddHours(-1), endsAt: DateTimeOffset.UtcNow.AddHours(2));
        var typeId = await TestData.InsertTicketTypeAsync(Factory.ConnectionString, eventId);
        var orderId = await OrderTestHelpers.InsertOrderAsync(
            Factory.ConnectionString, TestData.OrganizerA, eventId, "buyer-1", "paid", [new(typeId, 1, 25.00m, "General admission")], tickets: true);
        var code = await OrderTestHelpers.ScalarAsync<string>(Factory.ConnectionString, $"SELECT code FROM tickets WHERE order_id = '{orderId}'");
        var client = ClientFor($"user-{role}", TestData.OrganizerA, [role]);

        using var request = Request(method, $"/api/v1/events/{eventId}/check-ins");
        request.Content = JsonContent.Create(new { ticketCode = code });
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var response = await client.SendAsync(request);

        response.StatusCode.ShouldBe(expected, await response.Content.ReadAsStringAsync());
        if (expected == HttpStatusCode.Forbidden)
        {
            await ShouldBeForbiddenAsync(response);
            (await OrderTestHelpers.ScalarAsync<long>(Factory.ConnectionString, "SELECT count(*) FROM check_ins")).ShouldBe(0);
        }
    }

    /// <summary>A refusal comes before validation: an invalid body from a forbidden role is 403, not 400.</summary>
    [Fact]
    public async Task A_forbidden_role_gets_403_before_the_check_in_body_is_validated()
    {
        var eventId = await TestData.InsertEventAsync(Factory.ConnectionString, title: "Live");
        var manager = ClientFor("manny", TestData.OrganizerA, [TestTokens.EventManager]);

        using var request = Request("POST", $"/api/v1/events/{eventId}/check-ins");
        request.Content = JsonContent.Create(new { ticketCode = "  " });
        var response = await manager.SendAsync(request);

        await ShouldBeForbiddenAsync(response);
    }
    /// <summary>
    /// Feature 012 (T011): the two notification permissions exist as authorization policies and only organizer-admin holds them
    /// (the HTTP matrix for the ten operations is added with the endpoints in US4).
    /// </summary>
    [Theory]
    [InlineData(TestTokens.OrganizerAdmin, true)]
    [InlineData(TestTokens.EventManager, false)]
    [InlineData(TestTokens.DoorStaff, false)]
    [InlineData("attendee", false)]
    [InlineData("guest", false)]
    public async Task Only_organizer_admin_holds_the_notification_policies(string role, bool held)
    {
        var provider = Factory.Services.GetRequiredService<IAuthorizationPolicyProvider>();
        var permissions = RolePermissions.For([role]);

        foreach (var permission in new[] { Permissions.NotificationsRead, Permissions.NotificationsManage })
        {
            (await provider.GetPolicyAsync(permission)).ShouldNotBeNull();
            permissions.Contains(permission).ShouldBe(held);
        }
    }

    private static HttpRequestMessage NewResourceRequest(string method, string url)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (method is "POST" or "PUT")
        {
            request.Content = url.Contains("/ticket-types", StringComparison.Ordinal)
                ? JsonContent.Create(new { name = "New type", price = 10, currency = "EUR", quantity = 10, version = 1 })
                : JsonContent.Create(new { name = "New venue", addressLine1 = "Main St 1", city = "Berlin", country = "DE", timeZone = "Europe/Berlin", capacity = 100, version = 1 });
        }

        return request;
    }

    private async Task ShouldBeUnchangedAsync(Guid id)
    {
        var row = await TestData.ReadEventAsync(Factory.ConnectionString, id);
        row!.Title.ShouldBe("Existing");
        row.Version.ShouldBe(1);
        row.IsDeleted.ShouldBeFalse();
        (await TestData.CountEventsAsync(Factory.ConnectionString)).ShouldBe(1);
    }

    private static async Task ShouldBeForbiddenAsync(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        response.Headers.CacheControl!.NoStore.ShouldBeTrue();
        (await ReadJsonAsync(response))["status"]!.GetValue<int>().ShouldBe(403);
    }
}
