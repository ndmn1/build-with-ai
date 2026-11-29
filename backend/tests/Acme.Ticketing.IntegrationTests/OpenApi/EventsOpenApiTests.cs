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

        parameters.ShouldBe(["page", "pageSize", "title", "startsFrom", "startsTo", "sort"], ignoreOrder: true);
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

    private static string SchemaRef(JsonNode mediaType)
    {
        var reference = mediaType["schema"]!["$ref"]!.GetValue<string>();
        return reference[(reference.LastIndexOf('/') + 1)..];
    }
}
