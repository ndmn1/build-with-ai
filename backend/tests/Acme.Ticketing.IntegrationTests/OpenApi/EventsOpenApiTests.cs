using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.OpenApi;

/// <summary>SC-011, API-08: the v1 document describes the five event operations with HTTP contract types only.</summary>
public sealed class EventsOpenApiTests : IAsyncLifetime
{
    private static readonly string[] ErrorStatuses = ["400", "404", "405", "409", "413", "415", "500", "504"];

    private JsonNode _document = null!;

    public async ValueTask InitializeAsync()
    {
        await using var factory = new ApiFactory(new ApiFactoryOptions { Environment = "Development" });
        using var client = factory.CreateClient();
        _document = JsonNode.Parse(await client.GetStringAsync("/swagger/v1/swagger.json"))!;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Theory]
    [InlineData("/api/v1/events", "post", "201", "EventResponseEnvelope", "CreateEventRequest")]
    [InlineData("/api/v1/events", "get", "200", "EventResponseListEnvelope", null)]
    [InlineData("/api/v1/events/{id}", "get", "200", "EventResponseEnvelope", null)]
    [InlineData("/api/v1/events/{id}", "put", "200", "EventResponseEnvelope", "UpdateEventRequest")]
    [InlineData("/api/v1/events/{id}", "delete", "204", null, null)]
    public void Event_operation_is_documented(string path, string method, string success, string? responseSchema, string? requestSchema)
    {
        var operation = _document["paths"]![path]?[method];
        operation.ShouldNotBeNull($"{method.ToUpperInvariant()} {path} is missing");

        var responses = operation["responses"]!;
        responses[success].ShouldNotBeNull($"{method} {path} does not document {success}");
        if (responseSchema is not null)
        {
            SchemaRef(responses[success]!["content"]!["application/json"]!).ShouldBe(responseSchema);
        }

        if (requestSchema is not null)
        {
            SchemaRef(operation["requestBody"]!["content"]!["application/json"]!).ShouldBe(requestSchema);
        }

        foreach (var status in ErrorStatuses)
        {
            SchemaRef(responses[status]!["content"]!["application/problem+json"]!).ShouldEndWith("ProblemDetails");
        }
    }

    [Fact]
    public void The_list_operation_documents_its_query_parameters()
    {
        var parameters = _document["paths"]!["/api/v1/events"]!["get"]!["parameters"]!.AsArray()
            .Select(p => p!["name"]!.GetValue<string>())
            .ToList();

        parameters.ShouldBe(["page", "pageSize", "title", "startsFrom", "startsTo", "venueId", "sort"], ignoreOrder: true);
    }

    [Fact]
    public void Only_http_contract_types_appear_in_the_schemas()
    {
        var schemas = _document["components"]!["schemas"]!.AsObject().Select(s => s.Key).ToList();

        schemas.ShouldNotContain("Event");
        schemas.ShouldNotContain(name => name.Contains("Command", StringComparison.Ordinal) || name.Contains("Query", StringComparison.Ordinal));
        schemas.ShouldAllBe(name =>
            name.EndsWith("Request", StringComparison.Ordinal)
            || name.EndsWith("Response", StringComparison.Ordinal)
            || name.Contains("Envelope", StringComparison.Ordinal)
            || name.EndsWith("ProblemDetails", StringComparison.Ordinal));
    }

    [Fact]
    public void The_venue_filter_is_an_optional_uuid()
    {
        var venueId = _document["paths"]!["/api/v1/events"]!["get"]!["parameters"]!.AsArray()
            .Single(p => p!["name"]!.GetValue<string>() == "venueId")!;

        venueId["in"]!.GetValue<string>().ShouldBe("query");
        (venueId["required"]?.GetValue<bool>() ?? false).ShouldBeFalse();
        venueId["schema"]!["format"]!.GetValue<string>().ShouldBe("uuid");
    }

    [Theory]
    [InlineData("CreateEventRequest")]
    [InlineData("UpdateEventRequest")]
    public void Create_and_update_requests_take_an_optional_venue_id(string schema)
    {
        var request = _document["components"]!["schemas"]![schema]!;
        var venueId = request["properties"]!["venueId"]!;

        venueId["format"]!.GetValue<string>().ShouldBe("uuid");
        (request["required"]?.AsArray().Select(r => r!.GetValue<string>()) ?? Enumerable.Empty<string>()).ShouldNotContain("venueId");
    }

    [Fact]
    public void The_event_response_adds_only_a_nullable_venue_with_id_and_name()
    {
        var schemas = _document["components"]!["schemas"]!;
        var properties = schemas["EventResponse"]!["properties"]!.AsObject();

        properties.Select(p => p.Key).ShouldBe(
            ["id", "title", "description", "startsAt", "endsAt", "venue", "version", "createdAt", "createdBy", "updatedAt", "updatedBy"],
            ignoreOrder: true);
        properties["venue"]!.ToJsonString().ShouldContain("EventVenueResponse");
        schemas["EventVenueResponse"]!["properties"]!.AsObject().Select(p => p.Key).ShouldBe(["id", "name"], ignoreOrder: true);
        schemas["EventResponse"]!.ToJsonString().ShouldNotContain("ticketTypes", Case.Insensitive);
        schemas["EventResponse"]!.ToJsonString().ShouldNotContain("tenant", Case.Insensitive);
    }

    private static string SchemaRef(JsonNode mediaType)
    {
        var reference = mediaType["schema"]!["$ref"]!.GetValue<string>();
        return reference[(reference.LastIndexOf('/') + 1)..];
    }
}
