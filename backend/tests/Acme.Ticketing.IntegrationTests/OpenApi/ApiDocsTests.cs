using System.Net;
using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.Extensions.DependencyInjection;

namespace Acme.Ticketing.IntegrationTests.OpenApi;

/// <summary>US1-5, API-03, FR-018: the docs page and OpenAPI document.</summary>
public sealed class ApiDocsTests
{
    private static readonly string[] ErrorStatuses = ["400", "404", "405", "409", "413", "415", "500"];

    [Fact]
    public async Task Docs_are_served_in_development()
    {
        await using var factory = new ApiFactory(new ApiFactoryOptions { Environment = "Development" });
        using var client = factory.CreateClient();

        (await client.GetAsync("/swagger/v1/swagger.json")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.GetAsync("/swagger/index.html")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Docs_are_hidden_in_production_by_default()
    {
        await using var factory = new ApiFactory(new ApiFactoryOptions { Environment = "Production" });
        using var signedIn = factory.CreateClient(TestTokens.DefaultAdmin());
        using var anonymous = factory.CreateClient();

        // Not served: a signed-in caller finds nothing, and an anonymous one is refused first (FR-112).
        (await signedIn.GetAsync("/swagger/v1/swagger.json")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await signedIn.GetAsync("/swagger/index.html")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await anonymous.GetAsync("/swagger/v1/swagger.json")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Docs_can_be_enabled_in_production()
    {
        await using var factory = new ApiFactory(new ApiFactoryOptions
        {
            Environment = "Production",
            Settings = new Dictionary<string, string?> { ["ApiDocs:Enabled"] = "true" },
        });
        using var client = factory.CreateClient();

        (await client.GetAsync("/swagger/v1/swagger.json")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.GetAsync("/swagger/index.html")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Document_defines_a_bearer_scheme_applied_per_operation_not_globally()
    {
        var document = await GetDocumentAsync();

        var scheme = document["components"]!["securitySchemes"]!["Bearer"]!;
        scheme["type"]!.GetValue<string>().ShouldBe("http");
        scheme["scheme"]!.GetValue<string>().ShouldBe("bearer");

        // Feature 002 applies it to each protected operation (SecurityOpenApiTests), never to the whole document.
        document["security"].ShouldBeNull();
        Operations(document).ShouldAllBe(operation => operation["security"] != null);
    }

    [Fact]
    public async Task Every_v1_endpoint_is_documented_with_problem_details_errors()
    {
        await using var factory = new ApiFactory(new ApiFactoryOptions { Environment = "Development" });
        using var client = factory.CreateClient();
        var document = JsonNode.Parse(await client.GetStringAsync("/swagger/v1/swagger.json"))!;
        var descriptions = factory.Services.GetRequiredService<IApiDescriptionGroupCollectionProvider>()
            .ApiDescriptionGroups.Items.Single(g => g.GroupName == "v1").Items;

        descriptions.ShouldNotBeEmpty();
        foreach (var description in descriptions)
        {
            var path = "/" + description.RelativePath!.Split('?')[0];
            var operation = document["paths"]![path]?[description.HttpMethod!.ToLowerInvariant()];
            operation.ShouldNotBeNull($"{description.HttpMethod} {path} is missing from the document");
            foreach (var status in ErrorStatuses)
            {
                var response = operation["responses"]![status];
                response.ShouldNotBeNull($"{description.HttpMethod} {path} does not document {status}");
                response["content"]!["application/problem+json"].ShouldNotBeNull();
            }
        }
    }

    private static async Task<JsonNode> GetDocumentAsync()
    {
        await using var factory = new ApiFactory(new ApiFactoryOptions { Environment = "Development" });
        using var client = factory.CreateClient();
        return JsonNode.Parse(await client.GetStringAsync("/swagger/v1/swagger.json"))!;
    }

    internal static IEnumerable<JsonNode> Operations(JsonNode document) =>
        document["paths"]!.AsObject().SelectMany(path => path.Value!.AsObject().Select(op => op.Value!));
}
