using System.Net;
using System.Net.Http.Json;
using Acme.Ticketing.IntegrationTests.Infrastructure;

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
