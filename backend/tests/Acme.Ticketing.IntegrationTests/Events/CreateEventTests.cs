using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Events;

/// <summary>US2-1, US2-3; contracts/events-api.md Create; contracts/common-http.md "Model-binding errors".</summary>
public sealed class CreateEventTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    private static readonly DateTimeOffset FutureStart = new(2030, 3, 1, 19, 0, 0, TimeSpan.FromHours(7));

    [Fact]
    public async Task Create_returns_201_with_location_and_an_enveloped_event()
    {
        var response = await Client.PostAsJsonAsync("/api/v1/events", new
        {
            title = "Spring Jazz Night",
            description = "An evening of live jazz.",
            startsAt = "2030-03-01T19:00:00+07:00",
            endsAt = "2030-03-01T22:00:00+07:00",
        });

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var body = await ReadJsonAsync(response);
        body["meta"]!.AsObject().Count.ShouldBe(0);
        var data = body["data"]!;
        var id = data["id"]!.GetValue<Guid>();
        response.Headers.Location!.AbsolutePath.ShouldBe($"/api/v1/events/{id}");
        data["title"]!.GetValue<string>().ShouldBe("Spring Jazz Night");
        data["description"]!.GetValue<string>().ShouldBe("An evening of live jazz.");
        data["startsAt"]!.GetValue<string>().ShouldBe("2030-03-01T12:00:00Z");
        data["endsAt"]!.GetValue<string>().ShouldBe("2030-03-01T15:00:00Z");
        data["version"]!.GetValue<long>().ShouldBe(1);
        data["createdBy"]!.GetValue<string>().ShouldBe(DefaultUserId);
        data["updatedBy"]!.GetValue<string>().ShouldBe(DefaultUserId);
        data["createdAt"]!.GetValue<string>().ShouldEndWith("Z");
    }

    [Fact]
    public async Task Client_supplied_server_fields_are_ignored_and_the_tenant_comes_from_the_credential()
    {
        var clientId = Guid.NewGuid();
        var response = await Client.PostAsJsonAsync("/api/v1/events", new
        {
            id = clientId,
            version = 42,
            createdBy = "mallory",
            tenantId = TestData.OtherTenantId,
            title = "Spring Jazz Night",
            startsAt = FutureStart,
            endsAt = FutureStart.AddHours(3),
        });

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var data = (await ReadJsonAsync(response))["data"]!;
        var id = data["id"]!.GetValue<Guid>();
        id.ShouldNotBe(clientId);
        data["version"]!.GetValue<long>().ShouldBe(1);
        data["createdBy"]!.GetValue<string>().ShouldBe(DefaultUserId);
        data["tenantId"].ShouldBeNull();

        var row = await TestData.ReadEventAsync(Factory.ConnectionString, id);
        row!.TenantId.ShouldBe(ApiFactory.DefaultTenantId);
    }

    [Fact]
    public async Task A_200_character_title_with_surrounding_spaces_is_stored_trimmed()
    {
        var title = new string('t', 200);

        var response = await PostAsync(new { title = $"  {title}  ", startsAt = FutureStart, endsAt = FutureStart.AddHours(1) });

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var data = (await ReadJsonAsync(response))["data"]!;
        data["title"]!.GetValue<string>().ShouldBe(title);
        (await TestData.ReadEventAsync(Factory.ConnectionString, data["id"]!.GetValue<Guid>()))!.Title.ShouldBe(title);
    }

    [Fact]
    public async Task Blank_title_and_end_before_start_return_400_naming_both_fields()
    {
        var response = await PostAsync(new { title = "   ", startsAt = FutureStart, endsAt = FutureStart.AddHours(-1) });

        var errors = await ShouldBeValidationProblemAsync(response);
        errors["title"].ShouldNotBeNull();
        errors["endsAt"].ShouldNotBeNull();
    }

    [Theory]
    [InlineData(201, 10, "title")]
    [InlineData(20, 4001, "description")]
    public async Task Too_long_fields_return_400(int titleLength, int descriptionLength, string field)
    {
        var response = await PostAsync(new
        {
            title = new string('t', titleLength),
            description = new string('d', descriptionLength),
            startsAt = FutureStart,
            endsAt = FutureStart.AddHours(1),
        });

        (await ShouldBeValidationProblemAsync(response))[field].ShouldNotBeNull();
    }

    [Fact]
    public async Task Start_in_the_past_returns_400()
    {
        var start = DateTimeOffset.UtcNow.AddMinutes(-5);

        var response = await PostAsync(new { title = "Past", startsAt = start, endsAt = start.AddHours(1) });

        (await ShouldBeValidationProblemAsync(response))["startsAt"].ShouldNotBeNull();
    }

    [Fact]
    public async Task Missing_fields_return_400_naming_each()
    {
        var response = await PostAsync(new { description = "no title or times" });

        var errors = await ShouldBeValidationProblemAsync(response);
        errors["title"].ShouldNotBeNull(errors.ToJsonString());
        errors["startsAt"].ShouldNotBeNull(errors.ToJsonString());
        errors["endsAt"].ShouldNotBeNull(errors.ToJsonString());
    }

    [Fact]
    public async Task A_time_without_an_offset_returns_400_naming_the_field()
    {
        var response = await PostRawAsync("""{"title":"No offset","startsAt":"2030-03-01T19:00:00","endsAt":"2030-03-01T22:00:00Z"}""");

        var errors = await ShouldBeValidationProblemAsync(response);
        errors["startsAt"].ShouldNotBeNull();
        errors.Count.ShouldBe(1);
    }

    [Theory]
    [InlineData("{\"title\": \"Broken\", ")]
    [InlineData("not json at all")]
    [InlineData("")]
    public async Task Malformed_or_empty_json_returns_400_under_body(string json)
    {
        var response = await PostRawAsync(json);

        var errors = await ShouldBeValidationProblemAsync(response);
        errors["body"].ShouldNotBeNull();
        errors.Count.ShouldBe(1);
    }

    private Task<HttpResponseMessage> PostAsync(object body) => Client.PostAsJsonAsync("/api/v1/events", body);

    private Task<HttpResponseMessage> PostRawAsync(string json) =>
        Client.PostAsync("/api/v1/events", new StringContent(json, Encoding.UTF8, "application/json"));

    /// <summary>Every 400: problem+json, traceId and correlationId, and only camelCase field keys.</summary>
    internal static async Task<JsonObject> ShouldBeValidationProblemAsync(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        problem["status"]!.GetValue<int>().ShouldBe(400);
        problem["traceId"].ShouldNotBeNull();
        problem["correlationId"].ShouldNotBeNull();
        var errors = problem["errors"]!.AsObject();
        errors.Count.ShouldBeGreaterThan(0);
        foreach (var (key, _) in errors)
        {
            key.ShouldNotStartWith("$");
            key.ShouldNotBe("request");
            key.ShouldNotBeEmpty();
            char.IsLower(key[0]).ShouldBeTrue($"error key '{key}' is not camelCase");
        }

        return errors;
    }
}
