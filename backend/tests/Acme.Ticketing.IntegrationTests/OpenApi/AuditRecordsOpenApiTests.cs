using System.Net;
using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.OpenApi;

/// <summary>
/// FR-116, FR-127, API-08 (contracts/audit-records-api.md): the audit trail is read-only in the contract and on
/// the wire, and its response is an HTTP contract type without the organizer.
/// </summary>
public sealed class AuditRecordsOpenApiTests(ApiFactory factory) : IntegrationTestBase(factory), IAsyncLifetime
{
    private JsonNode _document = null!;

    public static TheoryData<string> WriteMethods { get; } = ["POST", "PUT", "PATCH", "DELETE"];

    public static TheoryData<string> AnyMethod { get; } = ["GET", "POST", "PUT", "PATCH", "DELETE"];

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

    [Fact]
    public void The_collection_has_only_a_get_operation_and_no_item_route()
    {
        var paths = _document["paths"]!.AsObject();

        paths["/api/v1/audit-records"]!.AsObject().Select(o => o.Key).ShouldBe(["get"]);
        paths.Select(p => p.Key).Where(p => p.StartsWith("/api/v1/audit-records/", StringComparison.Ordinal)).ShouldBeEmpty();
    }

    [Fact]
    public void The_list_documents_its_query_parameters_and_envelope()
    {
        var operation = _document["paths"]!["/api/v1/audit-records"]!["get"]!;

        operation["parameters"]!.AsArray().Select(p => p!["name"]!.GetValue<string>())
            .ShouldBe(["page", "pageSize", "itemType", "itemId", "actorId", "action", "occurredFrom", "occurredTo"], ignoreOrder: true);
        var reference = operation["responses"]!["200"]!["content"]!["application/json"]!["schema"]!["$ref"]!.GetValue<string>();
        reference.ShouldEndWith("/AuditRecordResponseListEnvelope");
        operation["description"]!.GetValue<string>().ShouldContain("Requires permission: audit:read");
    }

    [Fact]
    public void The_response_schema_has_no_organizer_and_no_domain_type_is_exposed()
    {
        var schemas = _document["components"]!["schemas"]!.AsObject();

        schemas.Select(s => s.Key).ShouldNotContain("AuditRecord");
        schemas.Select(s => s.Key).ShouldNotContain("AuditChange");
        var properties = schemas["AuditRecordResponse"]!["properties"]!.AsObject().Select(p => p.Key).ToList();
        properties.ShouldBe(["id", "occurredAt", "actor", "action", "itemType", "itemId", "outcome", "correlationId", "changes"], ignoreOrder: true);
        schemas["AuditRecordResponse"]!.ToJsonString().ShouldNotContain("tenant", Case.Insensitive);
    }

    [Theory]
    [MemberData(nameof(WriteMethods))]
    public async Task Writing_to_the_collection_gets_405_allowing_only_get(string method)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), "/api/v1/audit-records")
        {
            Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json"),
        };

        var response = await Client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.MethodNotAllowed);
        response.Content.Headers.Allow.ShouldBe(["GET"]);
        (await TestData.CountAuditRecordsAsync(Factory.ConnectionString)).ShouldBe(0);
    }

    [Theory]
    [MemberData(nameof(AnyMethod))]
    public async Task There_is_no_item_route(string method)
    {
        var id = await TestData.InsertAuditRecordAsync(Factory.ConnectionString, TestData.OrganizerA, DateTimeOffset.UtcNow);
        using var request = new HttpRequestMessage(new HttpMethod(method), $"/api/v1/audit-records/{id}");

        var response = await Client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await TestData.CountAuditRecordsAsync(Factory.ConnectionString)).ShouldBe(1);
    }
}
