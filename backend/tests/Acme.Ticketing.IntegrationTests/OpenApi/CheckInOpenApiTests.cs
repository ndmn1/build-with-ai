using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.OpenApi;

/// <summary>API-03, SC-509 (T045): the v1 document lists the four check-in operations with their permission, key header, responses and cursor parameters.</summary>
public sealed class CheckInOpenApiTests : IAsyncLifetime
{
    private JsonNode _document = null!;

    public async ValueTask InitializeAsync()
    {
        await using var development = new ApiFactory(new ApiFactoryOptions { Environment = "Development" });
        using var client = development.CreateClient();
        _document = JsonNode.Parse(await client.GetStringAsync("/swagger/v1/swagger.json"))!;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private JsonNode Operation(string path, string method) => _document["paths"]![path]![method]!;

    private static List<string> Responses(JsonNode operation) => [.. operation["responses"]!.AsObject().Select(r => r.Key)];

    [Theory]
    [InlineData("/api/v1/events/{eventId}/check-ins", "post", "check-ins:write")]
    [InlineData("/api/v1/events/{eventId}/check-ins", "get", "check-ins:read")]
    [InlineData("/api/v1/events/{eventId}/attendance", "get", "check-ins:read")]
    [InlineData("/api/v1/events/{eventId}/ticket-lookups", "post", "check-ins:write or check-ins:read")]
    public void Each_operation_is_documented_with_its_permission_and_the_common_errors(string path, string method, string permission)
    {
        var operation = Operation(path, method);

        operation["description"]!.GetValue<string>().ShouldContain($"Requires permission: {permission}.");
        var responses = Responses(operation);
        foreach (var status in new[] { "401", "403", "404", "429" })
        {
            responses.ShouldContain(status);
        }

        operation["parameters"]!.AsArray().Select(p => p!["name"]!.GetValue<string>()).ShouldContain("eventId");
    }

    [Fact]
    public void The_check_in_requires_the_idempotency_key_and_lists_201_400_422_and_the_refusal_types()
    {
        var operation = Operation("/api/v1/events/{eventId}/check-ins", "post");

        var header = operation["parameters"]!.AsArray().Single(p => p!["name"]!.GetValue<string>() == "Idempotency-Key")!;
        header["in"]!.GetValue<string>().ShouldBe("header");
        header["required"]!.GetValue<bool>().ShouldBeTrue();
        var responses = Responses(operation);
        foreach (var status in new[] { "201", "400", "404", "409", "422" })
        {
            responses.ShouldContain(status);
        }

        var text = operation.ToJsonString();
        foreach (var type in new[] { "ticket-code-not-recognized", "check-in-not-open", "ticket-for-different-event", "ticket-already-checked-in", "ticket-void" })
        {
            text.ShouldContain(type);
        }
    }

    [Theory]
    [InlineData("/api/v1/events/{eventId}/check-ins", "get")]
    [InlineData("/api/v1/events/{eventId}/attendance", "get")]
    [InlineData("/api/v1/events/{eventId}/ticket-lookups", "post")]
    public void The_read_operations_need_no_idempotency_key_and_list_200(string path, string method)
    {
        var operation = Operation(path, method);

        operation["parameters"]!.AsArray().Select(p => p!["name"]!.GetValue<string>()).ShouldNotContain("Idempotency-Key");
        Responses(operation).ShouldContain("200");
    }

    [Fact]
    public void The_list_documents_the_cursor_page_size_and_filters_but_no_sort()
    {
        var names = Operation("/api/v1/events/{eventId}/check-ins", "get")["parameters"]!.AsArray().Select(p => p!["name"]!.GetValue<string>()).ToList();

        names.ShouldBeSubsetOf(["eventId", "cursor", "pageSize", "gate", "staffId", "from", "to"]);
        foreach (var name in new[] { "cursor", "pageSize", "gate", "staffId", "from", "to" })
        {
            names.ShouldContain(name);
        }

        names.ShouldNotContain("sort");
    }

    [Fact]
    public void The_check_in_schemas_never_expose_the_organizer_the_buyer_or_the_full_code()
    {
        var schemas = _document["components"]!["schemas"]!.AsObject();

        foreach (var name in new[] { "CheckInResponse", "CheckInListItemResponse", "AttendanceResponse", "AttendanceTicketTypeResponse", "TicketLookupResponse", "TicketLookupCheckInResponse" })
        {
            schemas.Select(s => s.Key).ShouldContain(name);
            var text = schemas[name]!.ToJsonString();
            text.ShouldNotContain("tenant", Case.Insensitive);
            text.ShouldNotContain("buyer", Case.Insensitive);
            text.ShouldNotContain("email", Case.Insensitive);
        }

        schemas["CheckInRequest"]!["properties"]!.AsObject().Select(p => p.Key).ShouldBe(["ticketCode", "gate"], ignoreOrder: true);
        schemas["CheckInListItemResponse"]!["properties"]!.AsObject().Select(p => p.Key).ShouldContain("codePrefix");
        schemas["CheckInListItemResponse"]!["properties"]!.AsObject().Select(p => p.Key).ShouldNotContain("ticketCode");
    }
}
