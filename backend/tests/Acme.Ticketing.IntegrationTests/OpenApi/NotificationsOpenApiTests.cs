using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.OpenApi;

/// <summary>
/// API-03, API-15, SC-1208 (T097): the v1 document gains the ten notification operations with their permission, the 400, 401, 403, 404, 409, 422
/// and 429 responses and examples, and no existing path or method changes. The live-updates hub is not an HTTP operation, so it is not in the document.
/// </summary>
public sealed class NotificationsOpenApiTests : IAsyncLifetime
{
    private static readonly (string Path, string Method, string Permission)[] Operations =
    [
        ("/api/v1/notification-settings", "get", "notifications:read"),
        ("/api/v1/notification-settings", "put", "notifications:manage"),
        ("/api/v1/alert-preferences", "get", "notifications:read"),
        ("/api/v1/alert-preferences/{userId}", "get", "notifications:read"),
        ("/api/v1/alert-preferences/{userId}", "put", "notifications:manage"),
        ("/api/v1/alert-preferences/{userId}", "delete", "notifications:manage"),
        ("/api/v1/notification-messages", "get", "notifications:read"),
        ("/api/v1/notification-messages/{id}", "get", "notifications:read"),
        ("/api/v1/notification-messages", "post", "notifications:manage"),
        ("/api/v1/notification-messages/{id}/retries", "post", "notifications:manage"),
    ];

    /// <summary>Every path and method the document had before feature 012: none may change or disappear.</summary>
    private static readonly Dictionary<string, string[]> ExistingPaths = new()
    {
        ["/api/v1/events"] = ["get", "post"],
        ["/api/v1/events/{id}"] = ["get", "put", "delete"],
        ["/api/v1/audit-records"] = ["get"],
        ["/api/v1/venues"] = ["get", "post"],
        ["/api/v1/venues/{id}"] = ["get", "put", "delete"],
        ["/api/v1/events/{eventId}/ticket-types"] = ["get", "post"],
        ["/api/v1/events/{eventId}/ticket-types/{id}"] = ["get", "put", "delete"],
        ["/api/v1/me/orders"] = ["get", "post"],
        ["/api/v1/me/orders/{orderId}"] = ["get"],
        ["/api/v1/me/orders/{orderId}/pay"] = ["post"],
        ["/api/v1/me/orders/{orderId}/cancel"] = ["post"],
        ["/api/v1/orders"] = ["get"],
        ["/api/v1/orders/{orderId}"] = ["get"],
        ["/api/v1/orders/{orderId}/refund"] = ["post"],
        ["/api/v1/events/{eventId}/check-ins"] = ["get", "post"],
        ["/api/v1/events/{eventId}/attendance"] = ["get"],
        ["/api/v1/events/{eventId}/ticket-lookups"] = ["post"],
    };

    private JsonNode _document = null!;

    public async ValueTask InitializeAsync()
    {
        await using var development = new ApiFactory(new ApiFactoryOptions { Environment = "Development" });
        using var client = development.CreateClient();
        _document = JsonNode.Parse(await client.GetStringAsync("/swagger/v1/swagger.json", TestContext.Current.CancellationToken))!;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public static TheoryData<string, string, string> NotificationOperations()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var (path, method, permission) in Operations)
        {
            data.Add(path, method, permission);
        }

        return data;
    }

    private JsonNode Operation(string path, string method) => _document["paths"]![path]![method]!;

    private static List<string> Responses(JsonNode operation) => [.. operation["responses"]!.AsObject().Select(r => r.Key)];

    [Fact]
    public void The_document_still_has_every_earlier_path_and_method_and_gains_only_the_notification_paths()
    {
        var paths = _document["paths"]!.AsObject();

        foreach (var (path, methods) in ExistingPaths)
        {
            paths.Select(p => p.Key).ShouldContain(path);
            paths[path]!.AsObject().Select(m => m.Key).ShouldBe(methods, ignoreOrder: true, customMessage: path);
        }

        var added = paths.Select(p => p.Key).Except(ExistingPaths.Keys).Order().ToList();
        added.ShouldBe(
            ["/api/v1/alert-preferences", "/api/v1/alert-preferences/{userId}", "/api/v1/notification-messages", "/api/v1/notification-messages/{id}", "/api/v1/notification-messages/{id}/retries", "/api/v1/notification-settings"],
            ignoreOrder: true);
    }

    [Theory]
    [MemberData(nameof(NotificationOperations))]
    public void Each_operation_is_documented_with_its_permission_the_common_errors_and_an_example(string path, string method, string permission)
    {
        var operation = Operation(path, method);

        operation["description"]!.GetValue<string>().ShouldContain($"Requires permission: {permission}.");
        var responses = Responses(operation);
        foreach (var status in new[] { "400", "401", "403", "404", "409", "429" })
        {
            responses.ShouldContain(status);
        }

        operation.ToJsonString().ShouldContain("\"example\"");
    }

    [Fact]
    public void The_message_operations_document_the_new_problem_types_and_their_statuses()
    {
        var queue = Operation("/api/v1/notification-messages", "post");
        var retry = Operation("/api/v1/notification-messages/{id}/retries", "post");

        Responses(queue).ShouldContain("202");
        Responses(queue).ShouldContain("422");
        queue.ToJsonString().ShouldContain("notifications-off");
        Responses(retry).ShouldContain("202");
        retry.ToJsonString().ShouldContain("notification-not-retryable");
        queue["responses"]!["202"]!["content"]!["application/json"]!["example"].ShouldNotBeNull();
        retry["responses"]!["409"]!["content"]!["application/problem+json"]!["example"].ShouldNotBeNull();
    }

    [Fact]
    public void Put_of_a_preference_documents_201_and_200_and_delete_documents_204()
    {
        var put = Responses(Operation("/api/v1/alert-preferences/{userId}", "put"));

        put.ShouldContain("200");
        put.ShouldContain("201");
        Responses(Operation("/api/v1/alert-preferences/{userId}", "delete")).ShouldContain("204");
    }

    [Fact]
    public void The_lists_document_their_paging_and_filter_parameters_and_nothing_else()
    {
        string[] Names(string path) => [.. Operation(path, "get")["parameters"]!.AsArray().Select(p => p!["name"]!.GetValue<string>())];

        Names("/api/v1/alert-preferences").ShouldBe(["page", "pageSize"], ignoreOrder: true);
        Names("/api/v1/notification-messages").ShouldBe(["page", "pageSize", "status", "channel", "kind", "createdFrom", "createdTo", "sort"], ignoreOrder: true);
    }

    [Fact]
    public void The_schemas_never_expose_a_stored_address_the_organizer_or_the_dedupe_key()
    {
        var schemas = _document["components"]!["schemas"]!.AsObject();

        foreach (var name in new[] { "NotificationMessageResponse", "AlertPreferenceResponse", "NotificationSettingsResponse" })
        {
            schemas.Select(s => s.Key).ShouldContain(name);
            var text = schemas[name]!.ToJsonString();
            text.ShouldNotContain("tenant", Case.Insensitive);
            text.ShouldNotContain("dedupe", Case.Insensitive);
            text.ShouldNotContain("toAddress", Case.Insensitive);
        }

        schemas["NotificationMessageResponse"]!["properties"]!.AsObject().Select(p => p.Key).ShouldBe(
            ["id", "kind", "channel", "recipient", "status", "attempts", "reason", "createdAt", "sentAt", "eventMessageId"],
            ignoreOrder: true);
    }
}
