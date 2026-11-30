using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.OpenApi;

/// <summary>
/// FR-106, API-03 (research R34): the <c>Bearer</c> scheme is applied to every protected operation, which
/// documents its 401 and 403 ProblemDetails responses. Health endpoints are not protected operations.
/// </summary>
public sealed class SecurityOpenApiTests : IAsyncLifetime
{
    private JsonNode _document = null!;

    public static TheoryData<string> RefusalStatuses { get; } = ["401", "403", "429"];

    public async ValueTask InitializeAsync()
    {
        await using var factory = new ApiFactory(new ApiFactoryOptions { Environment = "Development" });
        using var client = factory.CreateClient();
        _document = JsonNode.Parse(await client.GetStringAsync("/swagger/v1/swagger.json"))!;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public void The_bearer_scheme_is_a_jwt_http_scheme()
    {
        var scheme = _document["components"]!["securitySchemes"]!["Bearer"]!;

        scheme["type"]!.GetValue<string>().ShouldBe("http");
        scheme["scheme"]!.GetValue<string>().ShouldBe("bearer");
        scheme["bearerFormat"]!.GetValue<string>().ShouldBe("JWT");
    }

    [Fact]
    public void Every_api_operation_requires_the_bearer_scheme()
    {
        var operations = ApiOperations().ToList();
        operations.ShouldNotBeEmpty();

        foreach (var (name, operation) in operations)
        {
            var security = operation["security"]?.AsArray();
            security.ShouldNotBeNull($"{name} has no security requirement");
            security.ShouldContain(requirement => requirement!.AsObject().ContainsKey("Bearer"), $"{name} does not require Bearer");
        }
    }

    [Theory]
    [MemberData(nameof(RefusalStatuses))]
    public void Every_api_operation_documents_the_refusal_as_problem_details(string status)
    {
        foreach (var (name, operation) in ApiOperations())
        {
            var response = operation["responses"]![status];
            response.ShouldNotBeNull($"{name} does not document {status}");
            response["content"]!["application/problem+json"]!["schema"]!["$ref"]!.GetValue<string>().ShouldEndWith("ProblemDetails", customMessage: name);
        }
    }

    [Theory]
    [InlineData("/api/v1/events", "get", "events:read")]
    [InlineData("/api/v1/events/{id}", "get", "events:read")]
    [InlineData("/api/v1/events", "post", "events:write")]
    [InlineData("/api/v1/events/{id}", "put", "events:write")]
    [InlineData("/api/v1/events/{id}", "delete", "events:write")]
    public void Each_protected_operation_names_its_permission(string path, string method, string permission)
    {
        var description = _document["paths"]![path]![method]!["description"]?.GetValue<string>();

        description.ShouldNotBeNull($"{method} {path} has no description");
        description.ShouldContain($"Requires permission: {permission}");
    }

    [Fact]
    public void Every_api_operation_names_exactly_one_permission()
    {
        foreach (var (name, operation) in ApiOperations())
        {
            var description = operation["description"]?.GetValue<string>() ?? string.Empty;
            System.Text.RegularExpressions.Regex.Count(description, "Requires permission: ").ShouldBe(1, name);
        }
    }

    [Fact]
    public void Health_endpoints_are_not_documented_as_protected_operations()
    {
        var paths = _document["paths"]!.AsObject();

        foreach (var path in paths.Where(p => p.Key.StartsWith("/health", StringComparison.Ordinal)))
        {
            foreach (var (_, operation) in path.Value!.AsObject())
            {
                operation!["security"].ShouldBeNull();
            }
        }
    }

    private IEnumerable<(string Name, JsonNode Operation)> ApiOperations() =>
        _document["paths"]!.AsObject()
            .Where(path => path.Key.StartsWith("/api/v1/", StringComparison.Ordinal))
            .SelectMany(path => path.Value!.AsObject().Select(op => ($"{op.Key.ToUpperInvariant()} {path.Key}", op.Value!)));
}
