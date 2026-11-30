using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Events;

/// <summary>US4-1, US4-2, US4-4, US4-5, clarification Q1; contracts/events-api.md Update.</summary>
public sealed class UpdateEventTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    public const string StaleDetail = "The event was changed by someone else. Fetch it again and retry.";

    private static readonly DateTimeOffset NewStart = new(2031, 5, 1, 18, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Update_returns_200_with_the_next_version_and_new_update_stamp()
    {
        var created = await CreateEventAsync();
        var id = created["id"]!.GetValue<Guid>();

        var response = await PutAsync(id, new
        {
            title = "Spring Jazz Night (extended)",
            description = (string?)null,
            startsAt = NewStart,
            endsAt = NewStart.AddHours(4),
            version = 1,
        });

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = await ReadJsonAsync(response);
        body["meta"]!.AsObject().Count.ShouldBe(0);
        var data = body["data"]!;
        data["title"]!.GetValue<string>().ShouldBe("Spring Jazz Night (extended)");
        data["description"].ShouldBeNull();
        data["startsAt"]!.GetValue<string>().ShouldBe("2031-05-01T18:00:00Z");
        data["version"]!.GetValue<long>().ShouldBe(2);
        data["createdAt"]!.GetValue<string>().ShouldBe(created["createdAt"]!.GetValue<string>());
        data["createdBy"]!.GetValue<string>().ShouldBe(DefaultUserId);
        data["updatedBy"]!.GetValue<string>().ShouldBe(DefaultUserId);
        DateTimeOffset.Parse(data["updatedAt"]!.GetValue<string>()).ShouldBeGreaterThan(DateTimeOffset.Parse(created["updatedAt"]!.GetValue<string>()));

        var fetched = (await ReadJsonAsync(await Client.GetAsync($"/api/v1/events/{id}")))["data"]!;
        fetched["version"]!.GetValue<long>().ShouldBe(2);
        fetched["title"]!.GetValue<string>().ShouldBe("Spring Jazz Night (extended)");
    }

    [Fact]
    public async Task A_stale_version_returns_409_and_changes_nothing()
    {
        var id = (await CreateEventAsync())["id"]!.GetValue<Guid>();

        var response = await PutAsync(id, Body("Stale write", version: 7));

        await ShouldBeConflictAsync(response);
        var row = await TestData.ReadEventAsync(Factory.ConnectionString, id);
        row!.Title.ShouldBe("Spring Jazz Night");
        row.Version.ShouldBe(1);
    }

    [Fact]
    public async Task Resending_an_identical_update_returns_409_and_changes_nothing()
    {
        var id = (await CreateEventAsync())["id"]!.GetValue<Guid>();
        var body = Body("Renamed once", version: 1);

        (await PutAsync(id, body)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var before = await TestData.ReadEventAsync(Factory.ConnectionString, id);
        var resent = await PutAsync(id, body);

        await ShouldBeConflictAsync(resent);
        var after = await TestData.ReadEventAsync(Factory.ConnectionString, id);
        after.ShouldBe(before);
        after!.Version.ShouldBe(2);
    }

    [Fact]
    public async Task An_update_with_unchanged_values_still_increments_the_version_and_a_resend_conflicts()
    {
        var created = await CreateEventAsync();
        var id = created["id"]!.GetValue<Guid>();
        var unchanged = UnchangedBody(created, version: 1);

        var response = await PutAsync(id, unchanged);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var data = (await ReadJsonAsync(response))["data"]!;
        data["version"]!.GetValue<long>().ShouldBe(2);
        data["title"]!.GetValue<string>().ShouldBe(created["title"]!.GetValue<string>());
        DateTimeOffset.Parse(data["updatedAt"]!.GetValue<string>()).ShouldBeGreaterThan(DateTimeOffset.Parse(created["updatedAt"]!.GetValue<string>()));
        var before = await TestData.ReadEventAsync(Factory.ConnectionString, id);
        before!.Version.ShouldBe(2);

        var resent = await PutAsync(id, unchanged);

        await ShouldBeConflictAsync(resent);
        (await TestData.ReadEventAsync(Factory.ConnectionString, id)).ShouldBe(before);
    }

    [Fact]
    public async Task A_missing_version_returns_400_naming_version()
    {
        var id = (await CreateEventAsync())["id"]!.GetValue<Guid>();

        var response = await PutAsync(id, new { title = "No version", startsAt = NewStart, endsAt = NewStart.AddHours(1) });

        (await CreateEventTests.ShouldBeValidationProblemAsync(response))["version"].ShouldNotBeNull();
    }

    [Fact]
    public async Task End_before_start_returns_400()
    {
        var id = (await CreateEventAsync())["id"]!.GetValue<Guid>();

        var response = await PutAsync(id, new { title = "Backwards", startsAt = NewStart, endsAt = NewStart.AddHours(-1), version = 1 });

        (await CreateEventTests.ShouldBeValidationProblemAsync(response))["endsAt"].ShouldNotBeNull();
    }

    [Theory]
    [InlineData(201, 10, "title")]
    [InlineData(20, 4001, "description")]
    public async Task Too_long_fields_return_400(int titleLength, int descriptionLength, string field)
    {
        var id = (await CreateEventAsync())["id"]!.GetValue<Guid>();

        var response = await PutAsync(id, new
        {
            title = new string('t', titleLength),
            description = new string('d', descriptionLength),
            startsAt = NewStart,
            endsAt = NewStart.AddHours(1),
            version = 1,
        });

        (await CreateEventTests.ShouldBeValidationProblemAsync(response))[field].ShouldNotBeNull();
    }

    [Fact]
    public async Task An_event_that_already_started_can_keep_its_start_but_not_move_to_another_past_time()
    {
        var pastStart = DateTimeOffset.UtcNow.AddDays(-2);
        var id = await TestData.InsertEventAsync(Factory.ConnectionString, title: "Started", startsAt: pastStart);
        var stored = (await ReadJsonAsync(await Client.GetAsync($"/api/v1/events/{id}")))["data"]!;
        var storedStart = DateTimeOffset.Parse(stored["startsAt"]!.GetValue<string>());

        var moved = await PutAsync(id, new { title = "Started", startsAt = storedStart.AddHours(-1), endsAt = storedStart.AddHours(5), version = 1 });
        (await CreateEventTests.ShouldBeValidationProblemAsync(moved))["startsAt"].ShouldNotBeNull();

        var kept = await PutAsync(id, new { title = "Started (renamed)", startsAt = storedStart, endsAt = storedStart.AddHours(5), version = 1 });
        kept.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Unknown_malformed_deleted_and_foreign_ids_return_404()
    {
        var deleted = await TestData.InsertEventAsync(Factory.ConnectionString, isDeleted: true);
        var foreign = await TestData.InsertEventAsync(Factory.ConnectionString, tenantId: TestData.OtherTenantId);

        foreach (var path in new[] { Guid.CreateVersion7().ToString(), "not-a-guid", deleted.ToString(), foreign.ToString() })
        {
            await GetEventTests.ShouldBeNotFoundAsync(await Client.PutAsJsonAsync($"/api/v1/events/{path}", Body("Anything", version: 1)));
        }

        (await TestData.ReadEventAsync(Factory.ConnectionString, foreign))!.Title.ShouldBe("Inserted event");
    }

    private Task<HttpResponseMessage> PutAsync(Guid id, object body) => Client.PutAsJsonAsync($"/api/v1/events/{id}", body);

    private static object Body(string title, long version) =>
        new { title, description = "Updated", startsAt = NewStart, endsAt = NewStart.AddHours(3), version };

    /// <summary>A PUT body that repeats the stored values exactly, as returned by the API.</summary>
    internal static object UnchangedBody(JsonNode stored, long version) => new
    {
        title = stored["title"]!.GetValue<string>(),
        description = stored["description"]?.GetValue<string>(),
        startsAt = stored["startsAt"]!.GetValue<string>(),
        endsAt = stored["endsAt"]!.GetValue<string>(),
        version,
    };

    internal static async Task ShouldBeConflictAsync(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        problem["detail"]!.GetValue<string>().ShouldBe(StaleDetail);
        problem["traceId"].ShouldNotBeNull();
        problem["correlationId"].ShouldNotBeNull();
    }
}
