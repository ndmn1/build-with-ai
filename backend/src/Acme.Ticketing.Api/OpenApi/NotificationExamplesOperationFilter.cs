using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Acme.Ticketing.Api.OpenApi;

/// <summary>
/// Adds request and response examples to the ten notification operations (feature 012 US4, API-03). Every example uses masked or invented
/// values; none is a real address. The shared filters add the error responses; this one adds the example bodies of the success
/// responses and of the two problem types the notification endpoints introduce.
/// </summary>
public sealed class NotificationExamplesOperationFilter : IOperationFilter
{
    private const string Settings = """
        { "enabled": true, "language": "en", "senderName": "Acme Events", "replyTo": "support@organizer.example", "smsSenderId": "ACME",
          "attendeeConfirmations": { "email": true, "sms": false }, "version": 3 }
        """;

    private const string SettingsRequest = """
        { "enabled": true, "language": "en", "senderName": "Acme Events", "replyTo": "support@organizer.example", "smsSenderId": "ACME",
          "attendeeConfirmations": { "email": true, "sms": false }, "version": 3 }
        """;

    private const string Preference = """
        { "userId": "jo", "email": "j***@o***.example", "phone": "+84 *** ** 67",
          "subscriptions": [ { "kind": "order-paid", "channel": "email", "changeKinds": [] },
                             { "kind": "event-changed", "channel": "email", "changeKinds": ["price", "capacity"] } ], "version": 1 }
        """;

    private const string PreferenceRequest = """
        { "email": "jo@organizer.example", "phone": "+84901234567", "version": 0,
          "subscriptions": [ { "kind": "order-paid", "channel": "email" },
                             { "kind": "event-changed", "channel": "email", "changeKinds": ["price", "capacity"] } ] }
        """;

    private const string Message = """
        { "id": "0192f7a0-3c1e-7a52-9d51-6f2b8c1a4e10", "kind": "alert-order-paid", "channel": "email", "recipient": "j***@o***.example",
          "status": "retrying", "attempts": 2, "reason": "timeout", "createdAt": "2027-03-01T10:15:00.000000Z", "sentAt": null,
          "eventMessageId": "0192f7a0-3c1e-7a52-9d51-6f2b8c1a4e11" }
        """;

    private const string QueuedMessage = """
        { "id": "0192f7a0-3c1e-7a52-9d51-6f2b8c1a4e12", "kind": "test", "channel": "email", "recipient": "o***@o***.example",
          "status": "queued", "attempts": 0, "reason": null, "createdAt": "2027-03-01T10:15:00.000000Z", "sentAt": null, "eventMessageId": null }
        """;

    private static readonly Dictionary<string, Example> Examples = new(StringComparer.Ordinal)
    {
        ["NotificationSettings.Get"] = new(null, new() { [200] = Wrap(Settings) }),
        ["NotificationSettings.Put"] = new(SettingsRequest, new() { [200] = Wrap(Settings) }),
        ["AlertPreferences.List"] = new(null, new() { [200] = Wrap("[" + Preference + "]", """{ "page": 1, "pageSize": 20, "totalCount": 1, "totalPages": 1 }""") }),
        ["AlertPreferences.Get"] = new(null, new() { [200] = Wrap(Preference) }),
        ["AlertPreferences.Put"] = new(PreferenceRequest, new() { [200] = Wrap(Preference), [201] = Wrap(Preference) }),
        ["AlertPreferences.Delete"] = new(null, new() { [404] = NotFound("No alert preference exists for user 'jo'.") }),
        ["NotificationMessages.List"] = new(null, new() { [200] = Wrap("[" + Message + "]", """{ "page": 1, "pageSize": 20, "totalCount": 1, "totalPages": 1 }""") }),
        ["NotificationMessages.Get"] = new(null, new() { [200] = Wrap(Message) }),
        ["NotificationMessages.QueueTest"] = new("""{ "channel": "email", "to": "ops@organizer.example" }""", new()
        {
            [202] = Wrap(QueuedMessage),
            [422] = Problem(422, "notifications-off", "Notifications are off", "Notifications are off for this organizer. Turn them on in the notification settings first."),
        }),
        ["NotificationMessages.Retry"] = new(null, new()
        {
            [202] = Wrap(QueuedMessage),
            [409] = Problem(409, "notification-not-retryable", "Notification not retryable", "Only a failed message can be retried; this one is sent."),
        }),
    };

    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(context);

        if (context.ApiDescription.ActionDescriptor is not ControllerActionDescriptor action
            || !Examples.TryGetValue($"{action.ControllerName}.{action.ActionName}", out var example))
        {
            return;
        }

        if (example.Request is not null && operation.RequestBody?.Content is { } requestContent)
        {
            foreach (var media in requestContent.Values.OfType<OpenApiMediaType>())
            {
                media.Example = JsonNode.Parse(example.Request);
            }
        }

        foreach (var (status, body) in example.Responses)
        {
            if (operation.Responses is not null
                && operation.Responses.TryGetValue(status.ToString(CultureInfo.InvariantCulture), out var response)
                && response.Content is { } content)
            {
                foreach (var media in content.Values.OfType<OpenApiMediaType>())
                {
                    media.Example = JsonNode.Parse(body);
                }
            }
        }
    }

    private static string Wrap(string data, string meta = "{}") => $$"""{ "data": {{data}}, "meta": {{meta}} }""";

    private static string Problem(int status, string slug, string title, string detail) =>
        $$"""
        { "type": "{{Infrastructure.ProblemTypes.Base}}{{slug}}", "title": "{{title}}", "status": {{status}}, "detail": "{{detail}}",
          "traceId": "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-00", "correlationId": "8d0f7a6c-5b1e-4f6a-9c53-2f1d6a7b9e10" }
        """;

    private static string NotFound(string detail) =>
        $$"""
        { "type": "https://tools.ietf.org/html/rfc9110#section-15.5.5", "title": "Not Found", "status": 404, "detail": "{{detail}}",
          "traceId": "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-00", "correlationId": "8d0f7a6c-5b1e-4f6a-9c53-2f1d6a7b9e10" }
        """;

    private sealed record Example(string? Request, Dictionary<int, string> Responses);
}
