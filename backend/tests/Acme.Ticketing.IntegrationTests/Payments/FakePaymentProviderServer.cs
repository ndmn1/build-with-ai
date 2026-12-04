using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Acme.Ticketing.IntegrationTests.Payments;

/// <summary>
/// A minimal Kestrel app on a random port that implements contracts/payment-provider.md with scripted status codes and
/// delays, and captures every request (T057). It stores nothing about charges: tests script what each call answers.
/// </summary>
public sealed class FakePaymentProviderServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly ConcurrentQueue<Func<HttpContext, Task<bool>>> _script = new();

    private FakePaymentProviderServer(WebApplication app, string baseUrl)
    {
        _app = app;
        BaseUrl = baseUrl;
    }

    /// <summary>The address to configure as <c>Payments:BaseUrl</c>, with a trailing slash.</summary>
    public string BaseUrl { get; }

    public ConcurrentQueue<CapturedRequest> Requests { get; } = new();

    /// <summary>The answer when nothing is scripted for a call.</summary>
    public Func<CapturedRequest, (int Status, object? Body)> Default { get; set; } = request => request.Method == "GET"
        ? (404, null)
        : (201, new { id = "ch_sbx_default", status = "succeeded" });

    /// <summary>Delay before every answer.</summary>
    public TimeSpan Delay { get; set; } = TimeSpan.Zero;

    public static async Task<FakePaymentProviderServer> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        var holder = new Holder();
        app.Run(context => holder.Server!.HandleAsync(context));
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        holder.Server = new FakePaymentProviderServer(app, address.TrimEnd('/') + "/");
        return holder.Server;
    }

    /// <summary>The next calls answer these statuses and bodies, in order.</summary>
    public void Script(params (int Status, object? Body)[] answers)
    {
        foreach (var (status, body) in answers)
        {
            _script.Enqueue(async context =>
            {
                await WriteAsync(context, status, body);
                return true;
            });
        }
    }

    public int Count(string method, string pathPrefix) =>
        Requests.Count(r => r.Method == method && r.Path.StartsWith(pathPrefix, StringComparison.Ordinal));

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    private async Task HandleAsync(HttpContext context)
    {
        string? text = null;
        if (context.Request.Method == "POST")
        {
            using var reader = new StreamReader(context.Request.Body);
            text = await reader.ReadToEndAsync();
        }

        var captured = new CapturedRequest(
            context.Request.Method,
            context.Request.Path.Value ?? string.Empty,
            context.Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase),
            string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text));
        Requests.Enqueue(captured);

        if (Delay > TimeSpan.Zero)
        {
            try
            {
                await Task.Delay(Delay, context.RequestAborted);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

        if (_script.TryDequeue(out var scripted) && await scripted(context))
        {
            return;
        }

        var (status, body) = Default(captured);
        await WriteAsync(context, status, body);
    }

    private static async Task WriteAsync(HttpContext context, int status, object? body)
    {
        context.Response.StatusCode = status;
        if (body is not null)
        {
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(JsonSerializer.Serialize(body));
        }
    }

    private sealed class Holder
    {
        public FakePaymentProviderServer? Server { get; set; }
    }
}

/// <summary>One request the fake provider received.</summary>
public sealed record CapturedRequest(string Method, string Path, Dictionary<string, string> Headers, JsonNode? Body);
