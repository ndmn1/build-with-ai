using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;

namespace Acme.Ticketing.IntegrationTests.Live;

/// <summary>One message the hub sent: the method (the update kind), its payload and when the client saw it.</summary>
public sealed record LiveMessage(string Method, JsonElement Payload, DateTimeOffset At)
{
    public string? Text(string name) => Payload.ValueKind == JsonValueKind.Object && Payload.TryGetProperty(name, out var value) ? value.ToString() : null;
}

/// <summary>
/// A SignalR client of <c>/api/v1/live</c> on an <see cref="ApiFactory"/> (feature 012 T076, quickstart.md step 4): connects with a token of
/// <see cref="TestTokens"/> over WebSockets of the in-memory server, records every message by method with the time it arrived, waits for a
/// number of messages or a timeout, and can reconnect (a new connection with the same token, keeping what was received).
/// </summary>
public sealed class LiveClient : IAsyncDisposable
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(20);

    private static readonly string[] Methods = ["connected", "availability", "orders", "check-ins", "event-changes", "resync"];

    private readonly ApiFactory _factory;
    private readonly string? _token;
    private readonly string _query;
    private readonly List<LiveMessage> _messages = [];
    private readonly object _lock = new();
    private HubConnection? _connection;
    private TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private LiveClient(ApiFactory factory, string? token, string query)
    {
        _factory = factory;
        _token = token;
        _query = query;
    }

    /// <summary>A client that will connect with <paramref name="token"/>; <paramref name="query"/> (for example <c>?tenantId=…</c>) is added to the URL as is.</summary>
    public static LiveClient For(ApiFactory factory, string? token, string query = "") => new(factory, token, query);

    public IReadOnlyList<LiveMessage> Messages
    {
        get
        {
            lock (_lock)
            {
                return [.. _messages];
            }
        }
    }

    /// <summary>Completes when the connection has closed (by the server, an abort, a drop or <see cref="StopAsync"/>).</summary>
    public Task Closed => _closed.Task;

    public HubConnectionState State => _connection?.State ?? HubConnectionState.Disconnected;

    public IReadOnlyList<LiveMessage> Of(string method) => [.. Messages.Where(m => m.Method == method)];

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        _closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = _factory.Server;
        var token = _token;
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(server.BaseAddress, "/api/v1/live" + _query), options =>
            {
                options.Transports = HttpTransportType.WebSockets;
                options.HttpMessageHandlerFactory = _ => server.CreateHandler();
                options.AccessTokenProvider = () => Task.FromResult(token);
                options.WebSocketFactory = async (context, ct) =>
                {
                    var socket = server.CreateWebSocketClient();
                    socket.ConfigureRequest = request =>
                    {
                        if (token is not null)
                        {
                            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token).ToString();
                        }
                    };
                    return await socket.ConnectAsync(context.Uri, ct);
                };
            })
            .Build();
        foreach (var method in Methods)
        {
            connection.On<JsonElement>(method, payload =>
            {
                lock (_lock)
                {
                    _messages.Add(new LiveMessage(method, payload.Clone(), DateTimeOffset.UtcNow));
                }
            });
        }

        connection.Closed += _ =>
        {
            _closed.TrySetResult();
            return Task.CompletedTask;
        };
        _connection = connection;
        await connection.StartAsync(cancellationToken);
    }

    /// <summary>Closes the connection and connects again with the same token; the messages received so far are kept.</summary>
    public async Task ReconnectAsync()
    {
        await StopAsync();
        await ConnectAsync();
    }

    public async Task StopAsync()
    {
        if (_connection is { } connection)
        {
            await connection.StopAsync();
            await connection.DisposeAsync();
            _connection = null;
        }

        _closed.TrySetResult();
    }

    /// <summary>Calls a method on the hub, which has none a client may call (the hub then answers with an error).</summary>
    public Task InvokeAsync(string method, params object[] arguments) =>
        (_connection ?? throw new InvalidOperationException("Not connected.")).InvokeCoreAsync(method, arguments);

    /// <summary>Waits until at least <paramref name="count"/> messages of <paramref name="method"/> (satisfying <paramref name="where"/>) have arrived.</summary>
    public async Task<IReadOnlyList<LiveMessage>> WaitForAsync(string method, int count = 1, Func<LiveMessage, bool>? where = null, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? DefaultTimeout);
        while (true)
        {
            var found = Messages.Where(m => m.Method == method && (where is null || where(m))).ToList();
            if (found.Count >= count)
            {
                return found;
            }

            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException($"Timed out waiting for {count} '{method}' message(s); got {found.Count} of {Messages.Count} messages: "
                    + string.Join(", ", Messages.Select(m => m.Method)));
            }

            await Task.Delay(20);
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync();
}

/// <summary>
/// A subscriber that connects over long polling by hand and then never polls again, so the hub's output for it fills and its writes wait: the
/// stalled client of research R132. It only needs the hub to accept it; it reads nothing after the handshake.
/// </summary>
public sealed class StalledLiveClient : IDisposable
{
    private readonly HttpClient _http;

    private StalledLiveClient(HttpClient http) => _http = http;

    public static async Task<StalledLiveClient> ConnectAsync(ApiFactory factory, string token)
    {
        var http = factory.CreateClient(token);
        using var negotiate = await http.PostAsync(new Uri("/api/v1/live/negotiate?negotiateVersion=1", UriKind.Relative), null);
        negotiate.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await negotiate.Content.ReadAsStringAsync());
        var id = json.RootElement.GetProperty("connectionToken").GetString()!;
        var url = new Uri($"/api/v1/live?id={Uri.EscapeDataString(id)}", UriKind.Relative);

        using (var first = await http.GetAsync(url))
        {
            first.EnsureSuccessStatusCode();
        }

        using var handshake = new StringContent("{\"protocol\":\"json\",\"version\":1}\u001e", Encoding.UTF8, "application/octet-stream");
        (await http.PostAsync(url, handshake)).EnsureSuccessStatusCode();
        using var second = await http.GetAsync(url);
        second.EnsureSuccessStatusCode();
        return new StalledLiveClient(http);
    }

    public void Dispose() => _http.Dispose();
}
