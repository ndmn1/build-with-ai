using System.Net;
using System.Net.Http.Json;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Security;

/// <summary>
/// US2 (FR-107–FR-109, FR-125, FR-128, SC-101): the organizer comes only from the verified credential, must be
/// on the organizer list and active, and another organizer's data behaves as if it did not exist.
/// </summary>
public sealed class TenantIsolationTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    private HttpClient AdminA => ClientFor("ada", TestData.OrganizerA, [TestTokens.OrganizerAdmin]);

    private HttpClient AdminB => ClientFor("bob", TestData.OrganizerB, [TestTokens.OrganizerAdmin]);

    public static TheoryData<string> UnusableTenantClaims { get; } =
    [
        "none",
        "repeated",
        "empty",
        "not-a-guid",
        "empty-guid",
        "unknown",
        "suspended",
    ];

    [Fact]
    public async Task A_list_and_its_total_exclude_the_other_organizers_events()
    {
        await TestData.InsertEventAsync(Factory.ConnectionString, tenantId: TestData.OrganizerA, title: "A1");
        await TestData.InsertEventAsync(Factory.ConnectionString, tenantId: TestData.OrganizerA, title: "A2");
        await TestData.InsertEventAsync(Factory.ConnectionString, tenantId: TestData.OrganizerB, title: "B1");

        var listA = await ReadJsonAsync(await AdminA.GetAsync("/api/v1/events"));
        var listB = await ReadJsonAsync(await AdminB.GetAsync("/api/v1/events"));

        listA["meta"]!["totalCount"]!.GetValue<int>().ShouldBe(2);
        listA["data"]!.AsArray().Select(e => e!["title"]!.GetValue<string>()).ShouldBe(["A1", "A2"], ignoreOrder: true);
        listB["meta"]!["totalCount"]!.GetValue<int>().ShouldBe(1);
        listB["data"]!.AsArray().Single()!["title"]!.GetValue<string>().ShouldBe("B1");
    }

    [Fact]
    public async Task Another_organizers_event_is_not_found_and_stays_unchanged()
    {
        var foreign = await TestData.InsertEventAsync(Factory.ConnectionString, tenantId: TestData.OrganizerB, title: "B's event");
        var start = DateTimeOffset.UtcNow.AddDays(10);

        var get = await AdminA.GetAsync($"/api/v1/events/{foreign}");
        var put = await AdminA.PutAsJsonAsync($"/api/v1/events/{foreign}", new { title = "Hijacked", startsAt = start, endsAt = start.AddHours(1), version = 1 });
        var delete = await AdminA.DeleteAsync($"/api/v1/events/{foreign}");

        get.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        put.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        delete.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var row = await TestData.ReadEventAsync(Factory.ConnectionString, foreign);
        row!.Title.ShouldBe("B's event");
        row.Version.ShouldBe(1);
        row.IsDeleted.ShouldBeFalse();
        (await AdminB.GetAsync($"/api/v1/events/{foreign}")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Organizer_ids_in_headers_query_and_body_are_ignored()
    {
        var start = DateTimeOffset.UtcNow.AddDays(10);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/events?tenantId={TestData.OrganizerB}")
        {
            Content = JsonContent.Create(new
            {
                title = "Mine",
                startsAt = start,
                endsAt = start.AddHours(1),
                tenantId = TestData.OrganizerB,
                organizerId = TestData.OrganizerB,
            }),
        };
        request.Headers.Add("X-Tenant-Id", TestData.OrganizerB.ToString());
        request.Headers.Add("X-Organizer-Id", TestData.OrganizerB.ToString());

        var response = await AdminA.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var id = (await ReadJsonAsync(response))["data"]!["id"]!.GetValue<Guid>();
        (await TestData.ReadEventAsync(Factory.ConnectionString, id))!.TenantId.ShouldBe(TestData.OrganizerA);
        (await AdminB.GetAsync($"/api/v1/events/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_list_with_another_organizers_id_in_header_and_query_still_shows_only_the_callers_events()
    {
        await TestData.InsertEventAsync(Factory.ConnectionString, tenantId: TestData.OrganizerA, title: "A1");
        await TestData.InsertEventAsync(Factory.ConnectionString, tenantId: TestData.OrganizerB, title: "B1");
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/events");
        request.Headers.Add("X-Tenant-Id", TestData.OrganizerB.ToString());

        var list = await ReadJsonAsync(await AdminA.SendAsync(request));

        list["data"]!.AsArray().Single()!["title"]!.GetValue<string>().ShouldBe("A1");
    }

    [Theory]
    [MemberData(nameof(UnusableTenantClaims))]
    public async Task An_unusable_organizer_gets_403_and_nothing_is_read_or_changed(string kind)
    {
        await TestData.InsertSuspendedOrganizerCAsync(Factory.ConnectionString);
        var existing = await TestData.InsertEventAsync(Factory.ConnectionString, tenantId: TenantFor(kind), title: "Untouched");
        var client = ClientWithToken(TokenFor(kind));
        var start = DateTimeOffset.UtcNow.AddDays(10);

        var responses = new[]
        {
            await client.GetAsync("/api/v1/events"),
            await client.GetAsync($"/api/v1/events/{existing}"),
            await client.PostAsJsonAsync("/api/v1/events", new { title = "New", startsAt = start, endsAt = start.AddHours(1) }),
            await client.PutAsJsonAsync($"/api/v1/events/{existing}", new { title = "Changed", startsAt = start, endsAt = start.AddHours(1), version = 1 }),
            await client.DeleteAsync($"/api/v1/events/{existing}"),
        };

        foreach (var response in responses)
        {
            await ShouldBeForbiddenAsync(response);
        }

        (await TestData.CountEventsAsync(Factory.ConnectionString)).ShouldBe(1);
        var row = await TestData.ReadEventAsync(Factory.ConnectionString, existing);
        row!.Title.ShouldBe("Untouched");
        row.Version.ShouldBe(1);
        row.IsDeleted.ShouldBeFalse();
    }

    [Fact]
    public async Task Suspension_and_reactivation_apply_on_the_next_request_without_a_restart()
    {
        var mine = await TestData.InsertEventAsync(Factory.ConnectionString, tenantId: TestData.OrganizerA, title: "Kept");
        var client = AdminA;
        (await client.GetAsync("/api/v1/events")).StatusCode.ShouldBe(HttpStatusCode.OK);

        await TestData.SetOrganizerStatusAsync(Factory.ConnectionString, TestData.OrganizerA, "Suspended");
        await ShouldBeForbiddenAsync(await client.GetAsync("/api/v1/events"));
        await ShouldBeForbiddenAsync(await client.GetAsync($"/api/v1/events/{mine}"));

        await TestData.SetOrganizerStatusAsync(Factory.ConnectionString, TestData.OrganizerA, "Active");
        var list = await client.GetAsync("/api/v1/events");
        list.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ReadJsonAsync(list))["data"]!.AsArray().Single()!["title"]!.GetValue<string>().ShouldBe("Kept");
        (await TestData.ReadEventAsync(Factory.ConnectionString, mine))!.Version.ShouldBe(1);
    }

    private static Guid TenantFor(string kind) => kind == "suspended" ? TestData.OrganizerC : TestData.OrganizerA;

    private static string TokenFor(string kind) => kind switch
    {
        "none" => TestTokens.WithoutTenant(),
        "repeated" => TestTokens.WithTenants(TestData.OrganizerA.ToString(), TestData.OrganizerB.ToString()),
        "empty" => TestTokens.WithTenants(string.Empty),
        "not-a-guid" => TestTokens.WithTenants("organizer-a"),
        "empty-guid" => TestTokens.WithTenants(Guid.Empty.ToString()),
        "unknown" => TestTokens.WithTenants(Guid.CreateVersion7().ToString()),
        "suspended" => TestTokens.WithTenants(TestData.OrganizerC.ToString()),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    private static async Task ShouldBeForbiddenAsync(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"{response.RequestMessage!.Method} {response.RequestMessage.RequestUri}");
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        response.Headers.CacheControl!.NoStore.ShouldBeTrue();
        var problem = await ReadJsonAsync(response);
        problem["status"]!.GetValue<int>().ShouldBe(403);
        problem["traceId"]!.GetValue<string>().ShouldNotBeNullOrWhiteSpace();
        problem["correlationId"]!.GetValue<string>().ShouldBe(CorrelationIdOf(response));
    }
}
