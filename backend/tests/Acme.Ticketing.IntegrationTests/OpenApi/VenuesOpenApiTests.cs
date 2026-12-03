using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.OpenApi;

/// <summary>API-03, API-15 (contracts/venues-api.md): the five venue operations, their errors and permissions, and 405.</summary>
public sealed class VenuesOpenApiTests(ApiFactory factory) : IntegrationTestBase(factory), IAsyncLifetime
{
    private static readonly string[] ErrorStatuses = ["400", "401", "403", "404", "405", "409", "413", "415", "500", "504"];

    private JsonNode _document = null!;

    public override async ValueTask InitializeAsync()
    {
        // The Development host seeds sample data, so it runs before the base class empties the database.
        await using (var development = new ApiFactory(new ApiFactoryOptions { Environment = "Development" }))
        {
            using var client = development.CreateClient();
            _document = JsonNode.Parse(await client.GetStringAsync("/swagger/v1/swagger.json"))!;
        }

        await base.InitializeAsync();
    }

    [Theory]
    [InlineData("/api/v1/venues", "post", "201", "VenueResponseEnvelope", "CreateVenueRequest", "venues:write")]
    [InlineData("/api/v1/venues", "get", "200", "VenueResponseListEnvelope", null, "venues:read")]
    [InlineData("/api/v1/venues/{id}", "get", "200", "VenueResponseEnvelope", null, "venues:read")]
    [InlineData("/api/v1/venues/{id}", "put", "200", "VenueResponseEnvelope", "UpdateVenueRequest", "venues:write")]
    [InlineData("/api/v1/venues/{id}", "delete", "204", null, null, "venues:write")]
    public void Venue_operation_is_documented(string path, string method, string success, string? responseSchema, string? requestSchema, string permission)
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
            responses[status].ShouldNotBeNull($"{method} {path} does not document {status}");
            SchemaRef(responses[status]!["content"]!["application/problem+json"]!).ShouldEndWith("ProblemDetails");
        }

        operation["description"]!.GetValue<string>().ShouldContain($"Requires permission: {permission}");
    }

    [Fact]
    public void The_list_operation_documents_its_query_parameters()
    {
        var parameters = _document["paths"]!["/api/v1/venues"]!["get"]!["parameters"]!.AsArray()
            .Select(p => p!["name"]!.GetValue<string>())
            .ToList();

        parameters.ShouldBe(["page", "pageSize", "name", "city", "country", "sort"], ignoreOrder: true);
    }

    [Fact]
    public void The_schemas_describe_the_contract_without_the_organizer()
    {
        var schemas = _document["components"]!["schemas"]!.AsObject();

        schemas.Select(s => s.Key).ShouldNotContain("Venue");
        schemas["VenueResponse"]!["properties"]!.AsObject().Select(p => p.Key).ShouldBe(
            ["id", "name", "addressLine1", "addressLine2", "city", "region", "postalCode", "country", "timeZone", "capacity",
             "version", "createdAt", "createdBy", "updatedAt", "updatedBy"],
            ignoreOrder: true);
        schemas["VenueResponse"]!.ToJsonString().ShouldNotContain("tenant", Case.Insensitive);
        schemas["CreateVenueRequest"]!["properties"]!.AsObject().Select(p => p.Key).ShouldBe(
            ["name", "addressLine1", "addressLine2", "city", "region", "postalCode", "country", "timeZone", "capacity"],
            ignoreOrder: true);
        schemas["UpdateVenueRequest"]!["properties"]!.AsObject().ContainsKey("version").ShouldBeTrue();
    }

    [Theory]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task Other_methods_on_the_collection_get_405_allowing_get_and_post(string method)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), "/api/v1/venues")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json"),
        };

        var response = await Client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.MethodNotAllowed);
        response.Content.Headers.Allow.ShouldBe(["GET", "POST"], ignoreOrder: true);
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PATCH")]
    public async Task Other_methods_on_an_item_get_405_allowing_get_put_and_delete(string method)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), $"/api/v1/venues/{Guid.CreateVersion7()}")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json"),
        };

        var response = await Client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.MethodNotAllowed);
        response.Content.Headers.Allow.ShouldBe(["GET", "PUT", "DELETE"], ignoreOrder: true);
    }

    private static string SchemaRef(JsonNode mediaType)
    {
        var reference = mediaType["schema"]!["$ref"]!.GetValue<string>();
        return reference[(reference.LastIndexOf('/') + 1)..];
    }
}
