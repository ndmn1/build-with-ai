using System.Net;
using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.OpenApi;

/// <summary>
/// API-03, API-15, FR-218, FR-220 (contracts/ticket-types-api.md): the v1 document describes the five nested ticket
/// type operations with their permission, error responses and the list's <c>meta.ticketsOffered</c>; other methods get
/// 405 with <c>Allow</c>.
/// </summary>
public sealed class TicketTypesOpenApiTests(ApiFactory factory) : IntegrationTestBase(factory), IAsyncLifetime
{
    private const string Collection = "/api/v1/events/{eventId}/ticket-types";
    private const string Item = "/api/v1/events/{eventId}/ticket-types/{id}";

    private static readonly string[] ErrorStatuses = ["400", "401", "403", "404", "405", "409", "500"];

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
    [InlineData(Collection, "post", "201", "TicketTypeResponseEnvelope", "CreateTicketTypeRequest", "ticket-types:write")]
    [InlineData(Collection, "get", "200", "TicketTypeListEnvelope", null, "ticket-types:read")]
    [InlineData(Item, "get", "200", "TicketTypeResponseEnvelope", null, "ticket-types:read")]
    [InlineData(Item, "put", "200", "TicketTypeResponseEnvelope", "UpdateTicketTypeRequest", "ticket-types:write")]
    [InlineData(Item, "delete", "204", null, null, "ticket-types:write")]
    public void Ticket_type_operation_is_documented(
        string path,
        string method,
        string success,
        string? responseSchema,
        string? requestSchema,
        string permission)
    {
        var operation = _document["paths"]![path]?[method];
        operation.ShouldNotBeNull($"{method.ToUpperInvariant()} {path} is missing");

        var responses = operation["responses"]!;
        responses[success].ShouldNotBeNull($"{method} {path} does not document {success}");
        if (responseSchema is not null)
        {
            SchemaRef(responses[success]!["content"]!["application/json"]!["schema"]!).ShouldBe(responseSchema);
        }

        if (requestSchema is not null)
        {
            SchemaRef(operation["requestBody"]!["content"]!["application/json"]!["schema"]!).ShouldBe(requestSchema);
        }

        foreach (var status in ErrorStatuses)
        {
            SchemaRef(responses[status]!["content"]!["application/problem+json"]!["schema"]!).ShouldEndWith("ProblemDetails");
        }

        operation["description"]!.GetValue<string>().ShouldContain($"Requires permission: {permission}");
    }

    [Fact]
    public void The_list_documents_its_query_parameters_and_tickets_offered()
    {
        var operation = _document["paths"]![Collection]!["get"]!;

        operation["parameters"]!.AsArray()
            .Where(p => p!["in"]!.GetValue<string>() == "query")
            .Select(p => p!["name"]!.GetValue<string>())
            .ShouldBe(["page", "pageSize", "sort"], ignoreOrder: true);

        var envelope = Schema("TicketTypeListEnvelope");
        var meta = Schema(SchemaRef(envelope["properties"]!["meta"]!));
        meta["properties"]!.AsObject().Select(p => p.Key)
            .ShouldBe(["page", "pageSize", "totalCount", "totalPages", "ticketsOffered"], ignoreOrder: true);
        SchemaRef(envelope["properties"]!["data"]!["items"]!).ShouldBe("TicketTypeResponse");
    }

    [Fact]
    public void The_price_is_a_number_and_no_organizer_is_exposed()
    {
        var response = Schema("TicketTypeResponse");
        response["properties"]!["price"]!["type"]!.ToJsonString().ShouldContain("number");
        Schema("CreateTicketTypeRequest")["properties"]!["price"]!["type"]!.ToJsonString().ShouldContain("number");
        response["properties"]!.AsObject().Select(p => p.Key).ShouldBe(
            ["id", "eventId", "name", "description", "price", "currency", "quantity", "salesStartsAt", "salesEndsAt",
             "version", "createdAt", "createdBy", "updatedAt", "updatedBy", "ticketsSold", "ticketsHeld", "ticketsAvailable"],
            ignoreOrder: true);
        response.ToJsonString().ShouldNotContain("tenant", Case.Insensitive);
        _document["components"]!["schemas"]!.AsObject().Select(s => s.Key).ShouldNotContain("TicketType");
    }

    [Fact]
    public async Task Another_method_on_the_collection_gets_405_with_allow()
    {
        var eventId = await TestData.InsertEventAsync(Factory.ConnectionString);

        var response = await Client.SendAsync(new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/events/{eventId}/ticket-types"));

        response.StatusCode.ShouldBe(HttpStatusCode.MethodNotAllowed);
        response.Content.Headers.Allow.ShouldBe(["GET", "POST"], ignoreOrder: true);
    }

    [Fact]
    public async Task Another_method_on_an_item_gets_405_with_allow()
    {
        var eventId = await TestData.InsertEventAsync(Factory.ConnectionString);
        var id = await TestData.InsertTicketTypeAsync(Factory.ConnectionString, eventId);

        var response = await Client.SendAsync(new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/events/{eventId}/ticket-types/{id}"));

        response.StatusCode.ShouldBe(HttpStatusCode.MethodNotAllowed);
        response.Content.Headers.Allow.ShouldBe(["GET", "PUT", "DELETE"], ignoreOrder: true);
    }

    private JsonNode Schema(string name) =>
        _document["components"]!["schemas"]![name] ?? throw new InvalidOperationException($"Schema {name} is missing.");

    private static string SchemaRef(JsonNode schema)
    {
        var reference = schema["$ref"]!.GetValue<string>();
        return reference[(reference.LastIndexOf('/') + 1)..];
    }
}
