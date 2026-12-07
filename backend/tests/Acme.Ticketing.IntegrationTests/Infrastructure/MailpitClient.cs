using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Acme.Ticketing.IntegrationTests.Infrastructure;

/// <summary>One mail Mailpit received, as the tests read it.</summary>
public sealed record MailpitMessage(string Id, string Subject, string From, IReadOnlyList<string> To, string? ReplyTo, string Text, string Html);

/// <summary>The Mailpit HTTP API (list, read, clear and count messages by recipient) for the notification tests (feature 012 T026).</summary>
public sealed class MailpitClient(string baseUrl) : IDisposable
{
    private readonly HttpClient _http = new() { BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/") };

    /// <summary>The messages Mailpit holds, newest first, without their bodies; <paramref name="recipient"/> keeps only mail to that address.</summary>
    public async Task<IReadOnlyList<MailpitMessage>> ListAsync(string? recipient = null, CancellationToken cancellationToken = default)
    {
        var url = recipient is null ? "api/v1/messages?limit=500" : $"api/v1/search?limit=500&query={Uri.EscapeDataString("to:" + recipient)}";
        var json = await _http.GetFromJsonAsync<JsonObject>(url, cancellationToken) ?? [];
        var messages = new List<MailpitMessage>();
        foreach (var node in json["messages"]?.AsArray() ?? [])
        {
            messages.Add(Summary(node!));
        }

        return messages;
    }

    /// <summary>The count of messages, optionally to one recipient.</summary>
    public async Task<int> CountAsync(string? recipient = null, CancellationToken cancellationToken = default) =>
        (await ListAsync(recipient, cancellationToken)).Count;

    /// <summary>One message with its text and HTML parts.</summary>
    public async Task<MailpitMessage> ReadAsync(string id, CancellationToken cancellationToken = default)
    {
        var node = await _http.GetFromJsonAsync<JsonObject>($"api/v1/message/{Uri.EscapeDataString(id)}", cancellationToken)
            ?? throw new InvalidOperationException("Mailpit returned no message.");
        var summary = Summary(node);
        return summary with { Text = node["Text"]?.GetValue<string>() ?? string.Empty, Html = node["HTML"]?.GetValue<string>() ?? string.Empty };
    }

    /// <summary>Deletes every message.</summary>
    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        using var response = await _http.DeleteAsync("api/v1/messages", cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    /// <summary>Waits until at least <paramref name="count"/> messages (to <paramref name="recipient"/> when given) have arrived and returns them.</summary>
    public async Task<IReadOnlyList<MailpitMessage>> WaitForAsync(int count, string? recipient = null, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(30));
        while (true)
        {
            var messages = await ListAsync(recipient, cancellationToken);
            if (messages.Count >= count || DateTime.UtcNow >= deadline)
            {
                return messages;
            }

            await Task.Delay(100, cancellationToken);
        }
    }

    public void Dispose() => _http.Dispose();

    private static MailpitMessage Summary(JsonNode node)
    {
        var to = (node["To"]?.AsArray() ?? []).Select(t => t?["Address"]?.GetValue<string>() ?? string.Empty).ToList();
        var replyTo = node["ReplyTo"]?.AsArray().FirstOrDefault()?["Address"]?.GetValue<string>();
        return new MailpitMessage(
            node["ID"]?.GetValue<string>() ?? string.Empty,
            node["Subject"]?.GetValue<string>() ?? string.Empty,
            node["From"]?["Address"]?.GetValue<string>() ?? string.Empty,
            to,
            replyTo,
            string.Empty,
            string.Empty);
    }
}
