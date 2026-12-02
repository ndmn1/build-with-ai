using System.Net;
using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Events;

/// <summary>US2-2, US2-4; FR-023, FR-029.</summary>
public sealed class GetEventTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    private static readonly string[] ExpectedFields =
        ["id", "title", "description", "startsAt", "endsAt", "venue", "version", "createdAt", "createdBy", "updatedAt", "updatedBy"];

    [Fact]
    public async Task Get_returns_every_response_field_and_nothing_else()
    {
        var created = await CreateEventAsync();
        var id = created["id"]!.GetValue<Guid>();

        var response = await Client.GetAsync($"/api/v1/events/{id}");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = await ReadJsonAsync(response);
        body["meta"]!.AsObject().Count.ShouldBe(0);
        var data = body["data"]!.AsObject();
        data.Select(p => p.Key).Order().ShouldBe(ExpectedFields.Order());
        data["title"]!.GetValue<string>().ShouldBe(created["title"]!.GetValue<string>());
        data["startsAt"]!.GetValue<string>().ShouldBe(created["startsAt"]!.GetValue<string>());
        data["version"]!.GetValue<long>().ShouldBe(1);
        data["createdBy"]!.GetValue<string>().ShouldBe(DefaultUserId);
        data["updatedBy"]!.GetValue<string>().ShouldBe(DefaultUserId);
        data["createdAt"]!.GetValue<string>().ShouldBe(data["updatedAt"]!.GetValue<string>());
        data["createdAt"]!.GetValue<string>().ShouldBe(created["createdAt"]!.GetValue<string>());
    }

    [Fact]
    public async Task Unknown_id_returns_404_problem_details()
    {
        await ShouldBeNotFoundAsync(await Client.GetAsync($"/api/v1/events/{Guid.CreateVersion7()}"));
    }

    [Fact]
    public async Task Malformed_id_returns_404_problem_details()
    {
        await ShouldBeNotFoundAsync(await Client.GetAsync("/api/v1/events/not-a-guid"));
    }

    [Fact]
    public async Task Another_organizers_event_returns_404()
    {
        var id = await TestData.InsertEventAsync(Factory.ConnectionString, tenantId: TestData.OtherTenantId);

        await ShouldBeNotFoundAsync(await Client.GetAsync($"/api/v1/events/{id}"));
    }

    [Fact]
    public async Task A_deleted_event_returns_404()
    {
        var id = await TestData.InsertEventAsync(Factory.ConnectionString, isDeleted: true);

        await ShouldBeNotFoundAsync(await Client.GetAsync($"/api/v1/events/{id}"));
    }

    internal static async Task ShouldBeNotFoundAsync(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        problem["status"]!.GetValue<int>().ShouldBe(404);
        problem["traceId"].ShouldNotBeNull();
        problem["correlationId"].ShouldNotBeNull();
    }
}
